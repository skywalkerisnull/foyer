using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using Prospera.Server.Data;
using Prospera.Server.Forecasts;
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
        query = request.StraightThrough ? query.ThatWentStraightThrough(db) : query.WithoutStraightThrough(db);
        if (request.LinkedBy != TransferLinker.Unspecified)
        {
            // Either side says so.
            var automatic = db.Transactions.Where(t => t.LinkedBy == LinkSource.Prospera);
            var wanted = request.LinkedBy == TransferLinker.Prospera;
            query = query.Where(t => (t.LinkedBy == LinkSource.Prospera || (t.TransferId != null && automatic.Any(a => a.TransferId == t.TransferId))) == wanted);
        }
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
        // One a person marked as a transfer to an account with transactions of its own is looked for there. Where Prospera marked it, anywhere: it may be wrong.
        var guessed = row.TransferId is null && row.TransferAccountId is not null && row.LinkedBy == LinkSource.Prospera;
        var awaited = row.TransferAccountId is { } waitingFor && await db.Accounts.AnyAsync(a => a.Id == waitingFor && a.Source == BalanceSource.Transactions, ct) ? row.TransferAccountId : null;
        if (row.IsTransfer && awaited is null && !guessed) throw AlreadyTransfer();
        if (row.IsSplit) throw AlreadySplit();
        (await db.Accounts.AsNoTracking().SingleAsync(a => a.Id == row.AccountId, ct)).RequireOpen();

        var (from, to) = (row.Date.AddDays(-OtherHalfDays), row.Date.AddDays(OtherHalfDays));
        // What went straight through the same account, too, where neither side is marked as gone elsewhere.
        var here = !row.IsTransfer && (await db.Accounts.Where(a => a.Id == row.AccountId).Select(a => a.Kind).SingleAsync(ct)).HoldsCash();
        var found = row.AmountCents == 0 ? [] : await db.Transactions.AsNoTracking()
            .Where(t => (t.TransferId == null || (t.AccountId != row.AccountId && db.Transactions.Any(o => o.TransferId == t.TransferId && o.Id != t.Id && o.AccountId == t.AccountId)))
                && (t.TransferAccountId == null || t.TransferAccountId == row.AccountId || t.LinkedBy == LinkSource.Prospera) && !t.IsSplit
                && t.AmountCents == -row.AmountCents && (t.AccountId != row.AccountId || (here && t.TransferAccountId == null)) && (guessed || awaited == null || t.AccountId == awaited)
                && t.Date >= from && t.Date <= to && db.Accounts.Any(a => a.Id == t.AccountId && a.ClosedOn == null))
            .ToListAsync(ct);
        // A transfer between two accounts is the likelier, however near one on this account is.
        var nearest = found.OrderBy(t => t.AccountId == row.AccountId).ThenBy(t => Math.Abs(t.Date.DayNumber - row.Date.DayNumber)).ThenByDescending(t => t.Date).ThenBy(t => t.Id).Take(OtherHalvesMax).ToList();
        return new() { Transactions = { await ToMessagesAsync(nearest, ct) } };
    }

    public override async Task<ListTransferSuggestionsResponse> ListTransferSuggestions(ListTransferSuggestionsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var suggestions = await TransferCandidates.SuggestAsync(db, TransferRules.Of(home), ct);
        var ids = suggestions.SelectMany(s => new[] { s.OutId, s.InId }).Distinct().ToList();
        var rows = await db.Transactions.AsNoTracking().Where(t => ids.Contains(t.Id)).ToListAsync(ct);
        var messages = (await ToMessagesAsync(rows, ct)).ToDictionary(m => m.Id);
        var response = new ListTransferSuggestionsResponse();
        var zeroedOut = messages.Values.Where(m => m.StraightThrough)
            .Select(m => m.AmountCents < 0 ? (Out: m.Id, In: m.TransferTransactionId) : (Out: m.TransferTransactionId, In: m.Id)).Distinct().ToDictionary(p => Guid.Parse(p.Out), p => Guid.Parse(p.In));
        foreach (var ((outId, inId, unambiguous, undone, _), onward) in StraightThrough.Joined(suggestions, zeroedOut))
        {
            // One that was removed in between is left out.
            if (messages.TryGetValue(outId.ToString(), out var outgoing) && messages.TryGetValue(inId.ToString(), out var incoming))
            {
                response.Suggestions.Add(new TransferSuggestion
                {
                    Outgoing = outgoing, Incoming = incoming, Undone = undone,
                    // One that undoes what was zeroed out is asked about by itself.
                    Unambiguous = unambiguous && !outgoing.StraightThrough && !incoming.StraightThrough,
                    Onward = onward is not null && messages.TryGetValue(onward.OutId.ToString(), out var went) && messages.TryGetValue(onward.InId.ToString(), out var got) ? new() { Outgoing = went, Incoming = got } : null,
                });
            }
        }

        return response;
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<LinkTransferResponse> LinkTransfer(LinkTransferRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        var outId = read.Id("out_id", request.OutId);
        var inId = read.Id("in_id", request.InId);
        if (outId is not null && outId == inId) read.Wrong("in_id", "Choose two different transactions.");
        var alikeId = read.OptionalId("alike_id", request.AlikeId);
        if (alikeId is not null && alikeId != outId && alikeId != inId) read.Wrong("alike_id", "Choose one of the two transactions.");
        var (goesId, comesId) = request.Onward is { } then ? (read.Id("onward", then.OutId), read.Id("onward", then.InId)) : (null, null);
        read.ThrowIfInvalid();
        Guid[] all = [.. new[] { outId, inId, goesId, comesId }.OfType<Guid>()];
        if (all.Distinct().Count() != all.Length) throw RpcErrors.Invalid("onward", "Choose each transaction once.");
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var (rows, accounts) = await LockAsync(all, ct);
        var (outgoing, incoming) = (rows.Single(r => r.Id == outId), rows.Single(r => r.Id == inId));
        // Prospera linked them to each other since the page was opened: what was asked for is so.
        if (goesId is null && outgoing.AccountId != incoming.AccountId && outgoing.TransferId is not null && outgoing.TransferId == incoming.TransferId && rows.Any(r => r.LinkedBy == LinkSource.Prospera))
        {
            var linked = await ToMessagesAsync([outgoing, incoming], ct);
            return new() { Outgoing = linked[0], Incoming = linked[1] };
        }

        // What was zeroed out as gone straight through gives way to the real transfer. Whoever asks for that says so.
        var passed = await db.Transactions.Where(t => all.Contains(t.Id)).ThatWentStraightThrough(db).ToListAsync(ct);
        Check(outgoing, incoming);
        var (goes, comes) = (rows.SingleOrDefault(r => r.Id == goesId), rows.SingleOrDefault(r => r.Id == comesId));
        if (goes is not null && comes is not null)
        {
            // Only what was zeroed out together: anything else is a transfer of its own.
            if (!(passed.Contains(incoming) && incoming.TransferId == goes.TransferId) && !(passed.Contains(outgoing) && outgoing.TransferId == comes.TransferId))
            {
                throw RpcErrors.Precondition("The two aren't what went straight through one account any more. Link each by itself.");
            }

            Check(goes, comes);
        }

        if (passed.Count > 0)
        {
            await TransferLinks.ClearAsync(db, changes, passed, accounts, ct);
            await db.SaveChangesAsync(ct);
        }

        await ClearedCategories.ClearAsync(db, changes, rows, ct);
        // What was said of a payment while it waited still holds when it came from where it was said to.
        Guid[] waited = incoming.TransferAccountId == outgoing.AccountId ? [incoming.Id] : [];
        if (comes is not null && comes.TransferAccountId == goes!.AccountId) waited = [.. waited, comes.Id];
        Link(outgoing, incoming, accounts);
        if (goes is not null && comes is not null) Link(goes, comes, accounts);
        // A purchase that is a transfer after all wasn't what a payment was for.
        await PaymentSettler.DissolveAsync(db, changes, rows, ct, waited);
        await db.SaveChangesAsync(ct);
        foreach (var came in new[] { incoming, comes }.OfType<TransactionEntity>()) await settler.SettleCertainAsync([came.AccountId], came.Date, came.Date, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        // What a person says of one is known of those like it.
        var followed = alikeId is { } alike ? await linker.LinkAlikeAsync(alike, alike == outId ? incoming.AccountId : outgoing.AccountId, ct)
            : request.OnlyThese ? new() : await linker.LinkFollowingAsync(ct);
        Guid[] ids = [outgoing.Id, incoming.Id];
        rows = await db.Transactions.AsNoTracking().Where(t => ids.Contains(t.Id)).ToListAsync(ct);
        if (rows.Count == 2) (outgoing, incoming) = (rows.Single(r => r.Id == outId), rows.Single(r => r.Id == inId));
        var messages = await ToMessagesAsync([outgoing, incoming], ct);
        return new() { Outgoing = messages[0], Incoming = messages[1], Followed = followed.Count > 0 ? followed : null };

        void Check(TransactionEntity left, TransactionEntity came)
        {
            // One that waits for the other's account is what it was waiting for, and a person knows better than a mark Prospera made.
            if ((left.TransferId is not null && !passed.Contains(left)) || (came.TransferId is not null && !passed.Contains(came))
                || (left.TransferAccountId is { } to && to != came.AccountId && left.LinkedBy != LinkSource.Prospera)
                || (came.TransferAccountId is { } source && source != left.AccountId && came.LinkedBy != LinkSource.Prospera))
            {
                throw AlreadyTransfer();
            }

            if (left.IsSplit || came.IsSplit) throw AlreadySplit();
            if (left.AccountId == came.AccountId) throw RpcErrors.Precondition("A transfer is between two different accounts. What went straight through one is zeroed out instead.");
            if (left.AmountCents >= 0 || left.AmountCents != -came.AmountCents) throw RpcErrors.Precondition("A transfer takes an amount out of one account and puts the same amount in the other.");
        }
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<LinkUnambiguousTransfersResponse> LinkUnambiguousTransfers(LinkUnambiguousTransfersRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await current.RequireAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var rules = TransferRules.Of(home);
        var accounts = await db.LockAccountsAsync((await TransferCandidates.FreeAsync(db, rules.RivalDays, ct)).Select(c => c.AccountId), ct);
        // Asked again now that nothing in these accounts can change. An account that only came up since is left for next time.
        var candidates = (await TransferCandidates.FreeAsync(db, rules.RivalDays, ct)).ToDictionary(c => c.Id);
        var pairs = TransferMatcher.Suggest([.. candidates.Values], rules.DaysApart, rules.RivalDays)
            .Where(s => s.Unambiguous && !candidates[s.OutId].Passed && !candidates[s.InId].Passed && accounts.ContainsKey(candidates[s.OutId].AccountId) && accounts.ContainsKey(candidates[s.InId].AccountId)).ToList();
        var ids = pairs.SelectMany(p => new[] { p.OutId, p.InId }).ToList();
        var rows = await db.Transactions.Where(t => ids.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
        await ClearedCategories.ClearAsync(db, changes, rows.Values, ct);
        foreach (var pair in pairs) Link(rows[pair.OutId], rows[pair.InId], accounts);
        await PaymentSettler.DissolveAsync(db, changes, [.. rows.Values], ct);
        await db.SaveChangesAsync(ct);
        var arrived = pairs.Select(p => rows[p.InId]).ToList();
        if (arrived.Count > 0) await settler.SettleCertainAsync([.. arrived.Select(r => r.AccountId)], arrived.Min(r => r.Date), arrived.Max(r => r.Date), ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Count = pairs.Count };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<MarkTransferToAccountResponse> MarkTransferToAccount(MarkTransferToAccountRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        var id = read.Id("transaction_id", request.TransactionId);
        var personId = read.OptionalId("person_id", request.PersonId);
        if (personId is not null && request.AccountId.Length > 0) read.Wrong("person_id", "Choose an account or a person, not both.");
        var targetId = personId is null ? read.Id("account_id", request.AccountId) : null;
        read.ThrowIfInvalid();
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var accountId = await db.Transactions.Where(t => t.Id == id).Select(t => (Guid?)t.AccountId).SingleOrDefaultAsync(ct) ?? throw RpcErrors.NotFound("Transaction");
        if (personId is { } theirsToBe) targetId = await NamedAccountAsync(theirsToBe, ct);
        // The other account is locked too, so where its balance comes from can't change meanwhile. Nothing on it changes, so it may be closed by now.
        var accounts = await db.LockAccountsAsync([accountId, targetId!.Value], ct);
        var target = accounts.GetValueOrDefault(targetId.Value) ?? throw RpcErrors.NotFound("Account");
        accounts[accountId].RequireOpen();
        var row = await db.Transactions.SingleOrDefaultAsync(t => t.Id == id, ct) ?? throw RpcErrors.NotFound("Transaction");
        // Prospera may have marked it the same since the page was opened: then it is the person's from now on.
        if (row.IsTransfer && !(row.TransferAccountId == target.Id && row.LinkedBy == LinkSource.Prospera)) throw AlreadyTransfer();
        if (row.IsSplit) throw AlreadySplit();
        if (target.Id == row.AccountId) throw RpcErrors.Precondition("A transfer is between two different accounts.");
        // Money moved after an account closed can't have gone there. On its last day it can: that is how it was emptied.
        if (target.ClosedOn is { } closed && row.Date > closed) throw RpcErrors.Invalid("account_id", "This account was closed before that day. Choose another one.");
        await ClearedCategories.ClearAsync(db, changes, [row], ct);
        changes.Record(RecordTypes.Transaction, row.Id, "marked", [new("transfer_account", null, target.Name)]);
        (row.TransferAccountId, row.LinkedBy, row.LinkedReason, row.LinkLotId) = (target.Id, LinkSource.Person, "", null);
        await PaymentSettler.DissolveAsync(db, changes, [row], ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        // The other side may be here already.
        if (target.Source == BalanceSource.Transactions)
        {
            await linker.LinkAsync([row.Id], ct);
            row = await db.Transactions.AsNoTracking().SingleAsync(t => t.Id == row.Id, ct);
        }

        var followed = request.Alike ? await linker.LinkAlikeAsync(row.Id, target.Id, ct) : new();
        return new() { Transaction = await ToMessageAsync(row, ct), Followed = followed.Count > 0 ? followed : null };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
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
            await TransferLinks.ClearAsync(db, changes, rows, accounts, ct, undone: true);
        }
        else
        {
            if (row.TransferAccountId is not { } targetId) throw RpcErrors.Precondition("This isn't a transfer.");
            var name = await db.Accounts.Where(a => a.Id == targetId).Select(a => a.Name).SingleAsync(ct);
            changes.Record(RecordTypes.Transaction, row.Id, "unlinked", [new("transfer_account", name, null)]);
            (row.TransferAccountId, row.LinkedBy, row.LinkedReason, row.LinkLotId) = (null, LinkSource.Undone, "", null);
            await PaymentSettler.DissolveAsync(db, changes, [row], ct);
            await ClearedCategories.RestoreAsync(db, changes, rows, ct);
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Transaction = await ToMessageAsync(row, ct) };
    }

    private static RpcException AlreadyTransfer() => RpcErrors.Precondition("This is already a transfer. Unlink it first.");

    private void Link(TransactionEntity outgoing, TransactionEntity incoming, IReadOnlyDictionary<Guid, AccountEntity> accounts)
    {
        var id = Guid.CreateVersion7();
        foreach (var row in new[] { outgoing, incoming })
        {
            (row.TransferId, row.TransferAccountId, row.LinkedBy, row.LinkedReason, row.LinkLotId) = (id, null, LinkSource.Person, "", null);
        }
        changes.Record(RecordTypes.Transfer, id, "linked", FieldChange.Between([], TransferLinks.Describe(outgoing, incoming, accounts)));
    }

    private Task UnlinkPairsAsync(IReadOnlyList<TransactionEntity> rows, IReadOnlyDictionary<Guid, AccountEntity> accounts, CancellationToken ct) =>
        TransferLinks.ClearAsync(db, changes, rows, accounts, ct, deleted: rows);
}

/// <summary>What undoing a transfer between two transactions takes, whoever asks for it.</summary>
internal static class TransferLinks
{
    /// <summary>
    /// Clears the links of these transactions, on both sides, and records it. The accounts of both sides must be locked and
    /// given; one that isn't there means the link was made after they were chosen, which is refused as stale.
    /// </summary>
    /// <param name="deleted">The transactions that are about to be deleted, which get no category back.</param>
    /// <param name="undone">A person said it isn't a transfer, so Prospera never links these again.</param>
    /// <param name="waiting">Those that were marked before their link was made. They go back to waiting for the other's account, by whoever marked them.</param>
    /// <param name="leaving">
    /// The transactions that go with an import being removed. A side that stays goes on waiting for the account the other was removed from, so it
    /// counts as it did.
    /// </param>
    /// <param name="why">Why Prospera does it by itself; null when a person asked.</param>
    /// <returns>Both sides of each.</returns>
    public static async Task<IReadOnlyList<TransactionEntity>> ClearAsync(
        ProsperaDbContext db, ChangeRecorder changes, IReadOnlyList<TransactionEntity> rows, IReadOnlyDictionary<Guid, AccountEntity> accounts, CancellationToken ct,
        bool undone = false, IReadOnlyCollection<Guid>? waiting = null, IReadOnlyCollection<Guid>? leaving = null, IReadOnlyList<TransactionEntity>? deleted = null, string? why = null)
    {
        var transferIds = rows.Where(r => r.TransferId is not null).Select(r => r.TransferId).Distinct().ToList();
        if (transferIds.Count == 0) return [];
        var sides = await db.Transactions.Where(t => transferIds.Contains(t.TransferId)).ToListAsync(ct);
        if (sides.Any(s => !accounts.ContainsKey(s.AccountId))) throw RpcErrors.Stale();
        var freed = new List<TransactionEntity>();
        foreach (var pair in sides.GroupBy(s => s.TransferId!.Value).ToList())
        {
            var (outgoing, incoming) = (pair.Single(r => r.AmountCents < 0), pair.Single(r => r.AmountCents > 0));
            changes.Record(RecordTypes.Transfer, pair.Key, "unlinked",
                [.. FieldChange.Between(Describe(outgoing, incoming, accounts), []), .. why is null ? [] : new FieldChange[] { new(PaymentLinker.By, null, PaymentLinker.Name), new("reason", null, why) }]);
            foreach (var (row, other) in new[] { (outgoing, incoming), (incoming, outgoing) })
            {
                row.TransferId = null;
                // One that passed straight through leaves nothing to wait for: its other side was on the same account.
                if (!StraightThrough.Is(row.AccountId, other.AccountId) && (waiting?.Contains(row.Id) == true || (leaving is not null && !leaving.Contains(row.Id) && leaving.Contains(other.Id)))) row.TransferAccountId = other.AccountId;
                else
                {
                    (row.LinkedBy, row.LinkedReason, row.LinkLotId) = (undone ? LinkSource.Undone : LinkSource.None, "", null);
                    if (leaving?.Contains(row.Id) != true && deleted?.Contains(row) != true) freed.Add(row);
                }
            }
        }

        await ClearedCategories.RestoreAsync(db, changes, freed, ct);
        // One whose other side only left with its import is a payment still.
        await PaymentSettler.DissolveAsync(db, changes, [.. sides.Where(s => !s.IsTransfer)], ct);
        return sides;
    }

    /// <summary>What the change record keeps about a transfer. One that passed straight through has only the one account.</summary>
    public static RecordedField[] Describe(TransactionEntity outgoing, TransactionEntity incoming, IReadOnlyDictionary<Guid, AccountEntity> accounts) =>
    [
        .. StraightThrough.Is(outgoing.AccountId, incoming.AccountId) ? new RecordedField[] { new("account", accounts[outgoing.AccountId].Name) }
            : [new("from_account", accounts[outgoing.AccountId].Name), new("to_account", accounts[incoming.AccountId].Name)],
        RecordedField.Date("date", outgoing.Date),
        RecordedField.Cents("amount_cents", incoming.AmountCents),
    ];
}
