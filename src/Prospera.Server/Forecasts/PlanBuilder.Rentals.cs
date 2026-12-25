using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Data;

namespace Prospera.Server.Forecasts;

public sealed partial class PlanBuilder
{
    private const string Interest = "INTEREST";

    /// <summary>
    /// What a rental's loan without terms costs a year, by property: the interest charged in its own transactions over the last
    /// year, as often as it comes, or else a recurring transfer to it that says it is interest. The gap says which, or that none is taken off.
    /// </summary>
    private async Task<Dictionary<Guid, long>> RentalInterestAsync(IReadOnlyList<RentalDetailEntity> rentals, HashSet<Guid> still, Dictionary<Guid, AccountEntity> open,
        IReadOnlyList<RecurringItemEntity> items, DateOnly start, List<Gap> gaps, CancellationToken ct)
    {
        var yearly = new Dictionary<Guid, long>();
        foreach (var rental in rentals.Where(r => r.LoanAccountId is { } id && still.Contains(id)))
        {
            var loan = open[rental.LoanAccountId!.Value];
            var name = open[rental.PropertyAccountId].Name;
            var ask = gaps.Any(g => g.AccountId == loan.Id && g.Kind == ForecastGapKind.NoPayingAccount) ? "Choose an open account to pay it from." : "Enter its rate and term.";
            var since = start.AddYears(-1);
            var charges = await db.Transactions.AsNoTracking()
                .Where(t => t.AccountId == loan.Id && t.Date >= since && t.Date < start && t.AmountCents < 0 && t.TransferId == null && t.TransferAccountId == null && t.MatchText.Contains(Interest))
                .GroupBy(t => t.Date).Select(g => new { Date = g.Key, Cents = -g.Sum(t => t.AmountCents) }).OrderBy(c => c.Date).ToListAsync(ct);
            // The average charge, as often as they come. One says nothing about how often that is.
            var span = charges.Count < 2 ? 0 : charges[^1].Date.DayNumber - charges[0].Date.DayNumber;
            var charged = span == 0 ? 0 : Forecasting.Rates.Portion(charges.Sum(c => c.Cents), Forecasting.Rates.Portion(365, charges.Count - 1, span), charges.Count);
            var cents = charged > 0 ? charged
                : items.Where(i => i.Kind == RecurringKind.Transfer && (i.AccountId == loan.Id || i.OtherAccountId == loan.Id) && i.Schedule.NextAfter(start.AddDays(-1)) is not null
                    && (i.MatchText.Contains(Interest, StringComparison.OrdinalIgnoreCase) || i.Name.Contains(Interest, StringComparison.OrdinalIgnoreCase)))
                    .Sum(i => Math.Abs(i.AmountNext(start).AmountCents) * i.Schedule.PerYear);
            if (cents > 0)
            {
                yearly[rental.PropertyAccountId] = cents;
                gaps.Add(new(ForecastGapKind.RentalInterestFromHistory, loan.Name,
                    $"Its interest isn't worked out from a rate, so what is taken off {name}'s rent for tax is what has been paid lately, and stays the same. {ask}", loan.Id, WeeklyCents: (cents + 51) / 52));
            }
            else
            {
                gaps.Add(new(ForecastGapKind.RentalInterestLeftOut, loan.Name,
                    $"Its interest isn't worked out from a rate, and can't be told from what is paid. None is taken off {name}'s rent, so the tax shown is too high. {ask}", loan.Id));
            }
        }

        return yearly;
    }
}
