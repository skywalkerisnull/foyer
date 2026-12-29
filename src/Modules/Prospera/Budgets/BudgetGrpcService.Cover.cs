using System.Data;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Accounts;
using Prospera.Server.Data;
using Prospera.Server.Forecasts;
using Prospera.Server.Infrastructure;
using Prospera.Server.Recurring;

namespace Prospera.Server.Budgets;

/// <summary>Which accounts won't cover what is due from them.</summary>
public sealed partial class BudgetGrpcService
{
    public override async Task<ListAccountShortfallsResponse> ListAccountShortfalls(ListAccountShortfallsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var today = clock.Today();
        await using var moment = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var (match, ahead) = (occurrences.Match, home.Get(ProsperaSettings.SafeWindow));
        var dues = (await occurrences.BetweenAsync(today.AddDays(-match.LateDays), today.AddDays(ahead - 1), ct))
            .SelectMany(o => new[] { DueOf(o, own: true, match), DueOf(o, own: false, match) }).OfType<(Guid AccountId, AccountDue Due)>().ToLookup(d => d.AccountId, d => d.Due);
        var paying = dues.Where(d => d.Any(due => due.Cents < 0)).Select(d => d.Key).ToList();
        // Nobody knows what is in one that is only a name.
        var names = await db.OnlyNamesAsync(today, ct);
        var accounts = (await db.Accounts.AsNoTracking().Include(a => a.Shares).Where(a => paying.Contains(a.Id) && a.ClosedOn == null && a.Source == BalanceSource.Transactions).ToListAsync(ct))
            .Where(a => a.Kind.HoldsCash() && !names.Contains(a.Id)).OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ThenBy(a => a.Id).ToList();
        var ids = accounts.Select(a => a.Id).ToList();
        var held = await balances.DetailAsync(db.Accounts.AsNoTracking().Where(a => ids.Contains(a.Id)), today, ct);
        var response = new ListAccountShortfallsResponse();
        // An account that opens later holds nothing to go by yet.
        foreach (var account in accounts.Where(a => held.ContainsKey(a.Id)))
        {
            var balance = held[account.Id].Cents;
            if (AccountCover.Of(balance, today, ahead, [.. dues[account.Id]]) is not { } shortage) continue;
            response.Shortfalls.Add(new AccountShortfall
            {
                AccountId = account.Id.ToString(), BudgetId = BudgetLines.BudgetOf(account, true)!.Value.ToString(), BalanceCents = balance, ShortCents = shortage.ShortCents,
                ShortFrom = shortage.ShortFrom.ToProto(), LowestOn = shortage.LowestOn.ToProto(), Counted = { shortage.Counted.Select(ToMessage) },
                NextTopUp = shortage.NextTopUp is { } topUp ? ToMessage(topUp) : null, Awaited = { shortage.Awaited.Select(ToMessage) },
            });
        }

        var records = await db.AccountRecordsAsync([.. response.Shortfalls.Select(s => Guid.Parse(s.AccountId))], today, RecordDays.Of(home), ct);
        foreach (var shortfall in response.Shortfalls)
        {
            if (!records.TryGetValue(Guid.Parse(shortfall.AccountId), out var known)) continue;
            (shortfall.LatestTransaction, shortfall.RecordsOld) = (known.Latest.ToProto(), known.IsOld);
        }

        await moment.CommitAsync(ct);
        return response;

        AccountDueLine ToMessage(AccountDue due) => new()
        {
            ItemId = due.ItemId.ToString(), Name = due.Name, Due = due.Due.ToProto(), CountedOn = due.CountedOn(today).ToProto(), AmountCents = due.Cents, Late = due.Late, OtherAccountHasIt = due.OtherHasIt, EnteredOn = due.EnteredOn.ToProto(),
        };
    }

    /// <summary>What an occurrence still has to do to one of its accounts. Null when that account has shown it, or nobody waits for it any more.</summary>
    private (Guid AccountId, AccountDue Due)? DueOf(ItemOccurrence each, bool own, PaymentMatch match)
    {
        var (item, occurrence) = each;
        if ((own ? item.AccountId : item.OtherAccountId) is not { } accountId) return null;
        // Each account goes by what it has shown itself, as each budget does.
        var elsewhere = occurrence.State == OccurrenceState.Paid && !(own ? occurrence.InAccount : occurrence.Other is not null);
        var state = elsewhere ? OccurrenceMatcher.Unpaid(occurrence.Due, clock.Today(), match) : occurrence.State;
        if (state is not (OccurrenceState.Due or OccurrenceState.Late)) return null;
        var cents = item.AmountOn(occurrence.Due).AmountCents;
        return (accountId, new(item.Id, item.Name, occurrence.Due, own ? cents : -cents, state == OccurrenceState.Late, elsewhere) { EnteredOn = own ? occurrence.Ahead?.InAccountOn : occurrence.Ahead?.InOtherOn });
    }
}
