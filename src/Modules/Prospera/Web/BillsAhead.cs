using Prospera.Contracts.V1;
using Prospera.Forecasting;
using Prospera.Server.Infrastructure;
using Prospera.Server.Recurring;
using Prospera.Server.Web.Components.Shared;

namespace Prospera.Server.Web;

/// <summary>A bill that comes quarterly or less often, on one of its dates.</summary>
/// <param name="Suggestion">What it was found as, when nobody has added it.</param>
/// <param name="Cents">What it's down for, more than zero.</param>
/// <param name="Last">When it was paid last and what it came to, if that is known.</param>
public sealed record SeldomBill(DateOnly Due, string Name, string AccountId, Contracts.V1.Frequency Frequency, long Cents, bool Varies, (DateOnly On, long Cents)? Last, string Href, RecurringSuggestion? Suggestion)
{
    public bool IsLikely => Suggestion is not null;
}

/// <summary>A year of bills from today: what those that were added come to each month, and the ones that are easily forgotten.</summary>
public sealed record BillsAhead(IReadOnlyList<(DateOnly Date, long Cents)> Months, IReadOnlyList<SeldomBill> Seldom)
{
    /// <summary>A year, so that a yearly bill is among them.</summary>
    private const int MonthsShown = 12;

    public static DateOnly Until(DateOnly today) => new DateOnly(today.Year, today.Month, 1).AddMonths(MonthsShown).AddDays(-1);

    /// <param name="due">What is due from today until <see cref="Until"/>.</param>
    public static BillsAhead Of(DateOnly today, IEnumerable<Occurrence> due, IReadOnlyList<RecurringItem> items, IEnumerable<RecurringSuggestion> found)
    {
        var first = new DateOnly(today.Year, today.Month, 1);
        var bills = due.Where(o => o.Kind == RecurringKind.Bill && o.State is OccurrenceState.Due or OccurrenceState.Late && o.Due.ToDay() >= today).ToList();
        var byId = items.ToDictionary(i => i.Id);
        var seldom = bills.Select(o => (Due: o, Item: byId.GetValueOrDefault(o.ItemId))).Where(b => b.Item is { } item && IsSeldom(item.Frequency)).Select(b =>
        {
            var varies = b.Item!.Amounts.LastOrDefault(a => a.From.ToDay() <= b.Due.Due.ToDay())?.Varies ?? b.Item.Varies;
            return new SeldomBill(b.Due.Due.ToDay(), b.Due.Name, b.Due.AccountId, b.Item.Frequency, Math.Abs(b.Due.PlannedCents), varies,
                b.Item.LastPaidOn is { } on ? (on.ToDay(), Math.Abs(b.Item.LastPaidCents)) : null, RecurringForms.Item(b.Item.Id), null);
        });
        var likely = found.Where(s => s.Kind == RecurringKind.Bill && IsSeldom(s.Frequency)).SelectMany(s =>
            new Schedule(Frequencies.FromProto(s.Frequency)!.Value, s.NextDue.ToDay()).Between(today, Until(today)).Select(day => new SeldomBill(day, BillWords.NameOf(s.MatchText), s.AccountId, s.Frequency,
                Math.Abs(s.AmountCents), s.Varies, (s.Evidence[^1].Date.ToDay(), Math.Abs(s.Evidence[^1].AmountCents)), $"/prospera/recurring/add?kind=bill&from={SuggestionItem.IdOf(s)}", s)));
        return new(
            [.. Enumerable.Range(0, MonthsShown).Select(first.AddMonths).Select(month => (month, bills.Where(o => o.Due.Year == month.Year && o.Due.Month == month.Month).Sum(o => Math.Abs(o.PlannedCents))))],
            [.. seldom.Concat(likely).OrderBy(b => b.Due).ThenBy(b => b.Name, StringComparer.OrdinalIgnoreCase)]);
    }

    private static bool IsSeldom(Contracts.V1.Frequency frequency) => Frequencies.FromProto(frequency)?.IsSeldom() == true;
}
