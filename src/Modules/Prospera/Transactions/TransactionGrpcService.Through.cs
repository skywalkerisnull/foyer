using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using Prospera.Server.Budgets;
using Prospera.Server.Data;
using Prospera.Server.Forecasts;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Transactions;

/// <summary>Money that came into an account and went straight out of it again: what may be that, and a person saying so.</summary>
public sealed partial class TransactionGrpcService
{
    private const int ThroughMax = 500;

    /// <summary>Remembered until any record changes: it reads every row whose amount came and went, and "Needs a look" and the Transfers page both ask.</summary>
    public override Task<ListStraightThroughResponse> ListStraightThrough(ListStraightThroughRequest request, ServerCallContext context) =>
        memory.AskAsync<ListStraightThroughResponse>(db, "straight-through", async (services, stopping) =>
        {
            var found = await services.GetRequiredService<TransactionGrpcService>().FindStraightThroughAsync(stopping);
            return () => Task.FromResult(found);
        }, found => found.CalculateSize() * HouseholdMemory.BytesEach, context.CancellationToken);

    private async Task<ListStraightThroughResponse> FindStraightThroughAsync(CancellationToken ct)
    {
        var pairs = await through.FindAsync(ct);
        var ids = pairs.SelectMany(p => new[] { p.OutId, p.InId }).ToArray();
        var newest = await NewestAsync(ids, ct);
        var (messages, place) = (newest.ToDictionary(m => m.Id), newest.Index().ToDictionary(m => m.Item.Id, m => m.Index));
        // One that was removed in between is left out.
        return new()
        {
            Pairs =
            {
                pairs.Where(p => messages.ContainsKey(p.OutId.ToString()) && messages.ContainsKey(p.InId.ToString())).Select(p => new StraightThroughPair
                {
                    Outgoing = messages[p.OutId.ToString()], Incoming = messages[p.InId.ToString()], Likely = p.IsLikely, Reason = p.Reason, Sender = p.Sender,
                    Doubt = p.Doubt switch
                    {
                        ThroughDoubt.None => StraightThroughDoubt.None,
                        ThroughDoubt.NoOtherSign => StraightThroughDoubt.NoOtherSign,
                        ThroughDoubt.DayBefore => StraightThroughDoubt.DayBefore,
                        ThroughDoubt.Repeats => StraightThroughDoubt.Repeats,
                        ThroughDoubt.Pay => StraightThroughDoubt.Pay,
                        ThroughDoubt.Days => StraightThroughDoubt.Days,
                        ThroughDoubt.HowItLeft => StraightThroughDoubt.HowItLeft,
                        ThroughDoubt.Several => StraightThroughDoubt.Several,
                        _ => StraightThroughDoubt.Undone,
                    },
                }).OrderBy(p => p.Doubt == StraightThroughDoubt.Pay ? StraightThroughDoubt.Repeats : p.Doubt).ThenBy(p => place[p.Incoming.Id]),
            },
        };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<SetStraightThroughResponse> SetStraightThrough(SetStraightThroughRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        if (request.Pairs.Count is 0 or > ThroughMax) read.Wrong("pairs", $"Choose 1 to {ThroughMax}.");
        var pairs = request.Pairs.Select(p => (Out: read.Id("pairs", p.OutId), In: read.Id("pairs", p.InId))).ToList();
        read.ThrowIfInvalid();
        var ids = pairs.SelectMany(p => new[] { p.Out!.Value, p.In!.Value }).ToArray();
        if (ids.Distinct().Count() != ids.Length) throw RpcErrors.Invalid("pairs", "Choose each transaction once.");
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var on = await db.Transactions.Where(t => ids.Contains(t.Id)).Select(t => t.AccountId).Distinct().ToListAsync(ct);
        var accounts = await db.LockAccountsAsync(on, ct);
        var rows = await db.Transactions.Where(t => ids.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
        var paying = rows.Count == 0 ? [] : await through.PayingAsync(ids, rows.Values.Min(r => r.Date), rows.Values.Max(r => r.Date), ct);
        var sharing = await budgetLines.SharingAsync(ct);
        LinkLotEntity? lot = null;
        var (linked, there) = (new List<TransactionEntity>(), 0);
        foreach (var pair in pairs)
        {
            var (outgoing, incoming) = (rows.GetValueOrDefault(pair.Out!.Value), rows.GetValueOrDefault(pair.In!.Value));
            // Prospera, or the other person, paired them since the page was opened: what was asked for is so.
            if (outgoing?.TransferId is { } known && known == incoming?.TransferId && outgoing.AccountId == incoming.AccountId)
            {
                there++;
                continue;
            }

            if (WhyNot(outgoing, incoming) is { } why)
            {
                if (pairs.Count == 1) throw why;
                continue;
            }

            if (lot is null) db.LinkLots.Add(lot = new() { Id = Guid.CreateVersion7(), At = time.GetUtcNow(), Origin = LinkLotOrigin.ZeroedOut });
            Link(outgoing!, incoming!, accounts);
            (outgoing!.LinkLotId, incoming!.LinkLotId) = (lot.Id, lot.Id);
            linked.AddRange([outgoing, incoming]);
        }

        await ClearedCategories.ClearAsync(db, changes, linked, ct);
        await PaymentSettler.DissolveAsync(db, changes, linked, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        var count = linked.Count / 2;
        return new() { Lot = new() { Count = count, Token = lot?.Id.ToString() ?? "" }, LeftCount = pairs.Count - count - there };

        // What a person says is enough, however unlikely. What it can't be is refused all the same.
        RpcException? WhyNot(TransactionEntity? outgoing, TransactionEntity? incoming)
        {
            if (outgoing is null || incoming is null) return RpcErrors.NotFound("Transaction");
            if (outgoing.AccountId != incoming.AccountId) return RpcErrors.Precondition("What goes straight through is on one account. Link these as a transfer.");
            var account = accounts[outgoing.AccountId];
            if (account.ClosedOn is not null) return RpcErrors.Precondition("The account is closed. Reopen it to change this.");
            if (!account.Kind.HoldsCash()) return RpcErrors.Precondition("Money only goes straight through an everyday, savings or offset account.");
            if (outgoing.IsTransfer || incoming.IsTransfer) return AlreadyTransfer();
            if (outgoing.IsSplit || incoming.IsSplit) return AlreadySplit();
            if (outgoing.AmountCents >= 0 || outgoing.AmountCents != -incoming.AmountCents) return RpcErrors.Precondition("The same amount has to come in and go out.");
            if (Math.Abs(outgoing.Date.DayNumber - incoming.Date.DayNumber) > OtherHalfDays) return RpcErrors.Precondition($"They are more than {OtherHalfDays} days apart.");
            if (paying.Contains(outgoing.Id) || paying.Contains(incoming.Id)) return RpcErrors.Precondition("One of them pays something recurring. Take it off that first.");
            // Zeroing them out would change what one budget owes the other.
            return BudgetOf(outgoing) != BudgetOf(incoming) ? RpcErrors.Precondition("The two count for different budgets. Say first that they are for the same one.") : null;
        }

        // By what was said of it, as neither has a category from then on.
        Guid? BudgetOf(TransactionEntity row) => sharing.From is { } from && row.Date >= from && sharing.BudgetByAccount.ContainsKey(row.AccountId)
            ? sharing.Resolve(row.AccountId, row.CategoryId, Sharing.OwnOf(row), row.Date).Budget : null;
    }
}
