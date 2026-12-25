using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Forecasting;
using Prospera.Server.Accounts;
using Prospera.Server.Data;
using Prospera.Server.Recurring;
using Prospera.Server.Transactions;
using CardTerms = Prospera.Forecasting.CardTerms;
using Indexation = Prospera.Forecasting.Indexation;
using LoanTerms = Prospera.Forecasting.LoanTerms;

namespace Prospera.Server.Forecasts;

public sealed partial class PlanBuilder
{
    /// <summary>How far back what records lack is made up for. Older ones lack too much for the recurring items to stand for it.</summary>
    private const int CatchUpDays = 35;

    /// <summary>
    /// What the opening balances don't have yet, all on the first day and with nothing for tax: what fell due before the start.
    /// Where an account's records are old and stop before the due date, it is taken to have happened. Where they go further, a
    /// bill or transfer that is late is still paid, and income that is late isn't counted until it arrives. A transfer that only
    /// one of its accounts has shown is put on the other when that one's records stop before it.
    /// </summary>
    private async Task<List<Flow>> CatchUpAsync(IReadOnlyList<RecurringItemEntity> items, IReadOnlyList<ItemOccurrence> due, IReadOnlyDictionary<Guid, PayDetailEntity> pays,
        Dictionary<Guid, AccountEntity> open, IReadOnlyList<PlanAccount> accounts, DateOnly start, List<Gap> gaps, CancellationToken ct)
    {
        var records = await db.AccountRecordsAsync([.. open.Keys], start, ct);
        // These bring themselves up to date: a card or an interest-only loan is repaid what it was charged, whenever that is.
        var own = accounts.Where(a => a.Terms is CardTerms or LoanTerms { Type: Forecasting.RepaymentType.InterestOnly }).Select(a => a.Id).ToHashSet();
        var ours = items.Select(i => i.Id).ToHashSet();
        var (flows, madeUp) = (new List<Flow>(), new HashSet<Guid>());
        foreach (var (item, occurrence) in due.Where(d => ours.Contains(d.Item.Id)))
        {
            var ends = item.OtherAccountId is { } end ? new[] { item.AccountId, end } : [item.AccountId];
            if (occurrence.State == OccurrenceState.Paid)
            {
                if (item.Kind != RecurringKind.Transfer || occurrence.PaidOn is not { } paidOn || paidOn >= start) continue;
                var ownCents = occurrence.ActualCents ?? occurrence.PlannedCents;
                (Guid Account, long Cents)? missing = !occurrence.InAccount ? (item.AccountId, ownCents) : occurrence.Other is null ? (item.OtherAccountId!.Value, -ownCents) : null;
                if (missing is not var (account, cents) || own.Contains(account) || !records.TryGetValue(account, out var seen) || (seen.Latest ?? open[account].OpeningDate) >= paidOn) continue;
                flows.Add(new(item.Id, item.Name, cents < 0 ? FlowKind.Bill : FlowKind.Income, account, null, Math.Abs(cents), new(Forecasting.Frequency.Once, start), Indexation.None));
                continue;
            }

            if (occurrence.Due >= start || occurrence.State is not (OccurrenceState.Due or OccurrenceState.Late or OccurrenceState.Missed)) continue;
            var kept = ends.Where(records.ContainsKey).ToList();
            var unseen = kept.Count > 0 && kept.All(a => records[a] is { IsOld: true, Latest: { } latest } && latest < occurrence.Due);
            if (!unseen)
            {
                // An account that has never had a transaction can't show that something is late.
                if (occurrence.State == OccurrenceState.Missed || kept.All(a => records[a].Latest is null)) continue;
                if (item.Kind == RecurringKind.Income)
                {
                    gaps.Add(new(ForecastGapKind.LateIncome, item.Name, $"{Web.MoneyText.Format(occurrence.PlannedCents)} was due on {Date(occurrence.Due)} and hasn't arrived, so it isn't counted. It will be once its transaction is here.", item.AccountId, item.Id));
                    continue;
                }
            }

            var planned = pays.GetValueOrDefault(item.Id)?.NetPerPayCents ?? occurrence.PlannedCents;
            var flow = ToFlow(item, start, null) with { AmountCents = Math.Abs(planned), Schedule = new(Forecasting.Frequency.Once, start), Index = Indexation.None };
            if (flow.ToAccount is { } to && own.Contains(to)) continue;
            flows.Add(flow);
            if (unseen) madeUp.UnionWith(kept);
            else gaps.Add(new(ForecastGapKind.LatePaidFirst, item.Name, $"{Web.MoneyText.Format(Math.Abs(planned))} was due on {Date(occurrence.Due)} and isn't in your transactions yet, so it is paid on the first day.", item.AccountId, item.Id));
        }

        foreach (var (id, record) in records.Where(r => r.Value is { IsOld: true, Latest: not null }).OrderBy(r => r.Value.Latest).ThenBy(r => r.Key))
        {
            gaps.Add(new(ForecastGapKind.OldRecords, open[id].Name,
                $"Its latest transaction is from {Date(record.Latest!.Value)}. " + (madeUp.Contains(id)
                    ? "The regular bills, pays and transfers due since then are counted as if they were on time, but nothing else that was spent is. "
                    : "What has happened since then isn't in its balance. ") + "Import a newer file.", id));
        }

        return flows;
    }

    /// <summary>
    /// The interest and dividends since 1 July that the transactions show, by category or by what the bank called them, for the
    /// first year's tax. An account that earns some and shows none is named.
    /// </summary>
    private async Task<List<EarnedBefore>> EarnedAsync(IReadOnlyList<PlanAccount> accounts, Dictionary<Guid, AccountEntity> open, DateOnly start, List<Gap> gaps, CancellationToken ct)
    {
        var july = new DateOnly(start.Month >= 7 ? start.Year : start.Year - 1, 7, 1);
        var cash = accounts.Where(a => open[a.Id].Kind.HoldsCash()).Select(a => a.Id).ToList();
        if (start == july) return [];

        var rows = await (from l in CategoryLines.Query(db, db.Transactions.AsNoTracking().Where(t => cash.Contains(t.AccountId) && t.Date >= july && t.Date < start && t.TransferId == null && t.TransferAccountId == null))
                          join t in db.Transactions on l.TransactionId equals t.Id
                          join c in db.Categories on l.CategoryId equals c.Id into sorted
                          from c in sorted.DefaultIfEmpty()
                          where l.AmountCents > 0 && (c == null || c.Kind == CategoryKind.Income)
                          select new { l.AccountId, l.AmountCents, t.MatchText, Category = c!.Name }).ToListAsync(ct);
        var earned = new List<EarnedBefore>();
        foreach (var row in rows)
        {
            bool Says(params string[] words) => words.Any(w => row.Category is null ? row.MatchText.Contains(w, StringComparison.OrdinalIgnoreCase) : row.Category.Contains(w, StringComparison.OrdinalIgnoreCase));
            if (Says("Interest")) earned.Add(new(row.AccountId, false, row.AmountCents));
            else if (Says("Dividend", "Distribution"))
            {
                // Its owners are taxed, who may not be the owners of the account it is paid to.
                var shares = accounts.Where(a => a.Type == AccountType.Shares).ToList();
                var from = shares.FirstOrDefault(a => a.Terms is Forecasting.GrowthTerms g && g.IncomePaidTo == row.AccountId) ?? (shares.Count == 1 ? shares[0] : null);
                earned.Add(new(from?.Id ?? row.AccountId, true, row.AmountCents));
            }
        }

        foreach (var account in accounts)
        {
            var dividends = account.Terms is Forecasting.GrowthTerms { IncomeYieldBp: > 0 };
            var interest = account is { OpeningCents: > 0, Terms: Forecasting.SavingsTerms savings } && (savings.BonusBp > 0 || savings.BaseRates.Any(r => r.RateBp > 0));
            if ((!dividends && !interest) || earned.Any(e => e.Account == account.Id && e.Dividends == dividends)) continue;
            gaps.Add(new(ForecastGapKind.EarnedBeforeLeftOut, account.Name,
                $"No {(dividends ? "dividends" : "interest")} from it since 1 July can be told from your transactions, so none is in this year's tax, which may be a little low. Give what it paid the category {(dividends ? "Dividends" : "Interest")}.", account.Id));
        }

        return [.. earned.GroupBy(e => (e.Account, e.Dividends)).Select(g => new EarnedBefore(g.Key.Account, g.Key.Dividends, g.Sum(e => e.Cents)))];
    }

    private static string Date(DateOnly day) => day.ToString("d MMMM yyyy", CultureInfo.InvariantCulture);
}
