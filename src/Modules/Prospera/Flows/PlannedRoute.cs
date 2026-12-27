using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Recurring;

namespace Prospera.Server.Flows;

/// <summary>Everything planned from one end to another in a period, and the dates it is made of.</summary>
/// <param name="OneWayCents">What is left of it when what is planned to come back is taken off.</param>
internal sealed record PlannedStep(End From, End To, long Cents, IReadOnlyList<ItemOccurrence> Dues, long OneWayCents);

/// <summary>The usual way money goes: what recurring pays, transfers and bills say should move in a period, whether or not it did.</summary>
internal sealed record PlannedRoute(IReadOnlyList<PlannedStep> Movements, IReadOnlyList<Loop> Loops)
{
    /// <param name="dues">The period's; those skipped are left out.</param>
    /// <param name="categories">Those of the pays and bills.</param>
    public static PlannedRoute Of(IEnumerable<ItemOccurrence> dues, IReadOnlyDictionary<Guid, CategoryEntity> categories)
    {
        var moved = dues.Where(d => d.Occurrence.State != OccurrenceState.Skipped && d.Occurrence.PlannedCents != 0).GroupBy(d => Ends(d.Item, d.Occurrence.PlannedCents)).ToDictionary(g => g.Key, g => g.ToList());
        var oneWay = moved.ToDictionary(m => m.Key, m => m.Value.Sum(d => Math.Abs(d.Occurrence.PlannedCents)));
        var loops = MoneyFlow.TakeOffLoops(oneWay);
        return new(
            [.. moved.Select(m => new PlannedStep(m.Key.From, m.Key.To, m.Value.Sum(d => Math.Abs(d.Occurrence.PlannedCents)), m.Value, oneWay[m.Key]))
                .OrderByDescending(m => m.Cents).ThenBy(m => m.From.Name, StringComparer.OrdinalIgnoreCase).ThenBy(m => m.To.Name, StringComparer.OrdinalIgnoreCase).ThenBy(m => m.From.Kind).ThenBy(m => m.To.Kind)],
            [.. loops.OrderByDescending(l => l.Cents)]);

        (End From, End To) Ends(RecurringItemEntity item, long cents)
        {
            var (here, there) = (AccountEnd(item.Account), item.OtherAccount is { } other ? AccountEnd(other) : item.CategoryId is { } id ? MoneyFlow.OutsideEnd(categories[id]) : new(FlowEndKind.NotSorted));
            return cents < 0 ? (here, there) : (there, here);
        }

        static End AccountEnd(AccountEntity account) => new(account.Source == BalanceSource.Transactions ? FlowEndKind.Account : FlowEndKind.ValuedAccount, account.Id, account.Name);
    }
}
