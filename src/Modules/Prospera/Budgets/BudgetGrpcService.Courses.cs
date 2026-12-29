using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Data;

namespace Prospera.Server.Budgets;

/// <summary>A set aside envelope as a goal on it is followed.</summary>
/// <param name="Input">What its figures come from. Its own weeks and the ends of the days asked for can be worked out.</param>
/// <param name="LeftCents">What its page says is left this week; zero when it isn't running.</param>
/// <param name="PlannedCents">The same less its bills that were paid by transactions without a category.</param>
/// <param name="Bills">Its unpaid bills, late ones too, as positive amounts.</param>
/// <param name="NotGivenAJobCents">What the budget's weekly plan has left over; null while no pay or contribution is known.</param>
/// <param name="Starts">The day weeks start on.</param>
internal sealed record EnvelopeCourse(EnvelopeInput Input, long LeftCents, long PlannedCents, IReadOnlyList<(DateOnly Due, long Cents)> Bills, long? NotGivenAJobCents, DayOfWeek Starts);

/// <summary>The figures of envelopes for their goals, so that they are the ones the budget pages show.</summary>
public sealed partial class BudgetGrpcService
{
    /// <param name="ids">The envelopes, all of them set aside.</param>
    /// <param name="ends">The days whose ends will be asked of the ledger.</param>
    /// <param name="until">The last day whose bills are wanted.</param>
    /// <param name="ct">Stops it.</param>
    internal async Task<IReadOnlyDictionary<Guid, EnvelopeCourse>> CoursesAsync(IReadOnlyCollection<Guid> ids, IReadOnlyList<DateOnly> ends, DateOnly until, CancellationToken ct)
    {
        var courses = new Dictionary<Guid, EnvelopeCourse>();
        if (ids.Count == 0) return courses;
        var today = clock.Today();
        var starts = (await weekRule.ReadAsync(ct)).Starts;
        var (week, near) = (BudgetCalendar.WeekStart(today, starts), today.AddYears(1));
        var items = await occurrences.ItemsAsync(ct);
        // What the outlook doesn't reach can only have been settled by hand.
        var settled = (await db.RecurringExceptions.Where(x => x.Due > near).Select(x => new { x.ItemId, x.Due }).ToListAsync(ct)).Select(x => (x.ItemId, x.Due)).ToHashSet();
        foreach (var budgetId in await db.Envelopes.Where(e => ids.Contains(e.Id)).Select(e => e.BudgetId).Distinct().ToListAsync(ct))
        {
            var scheme = await SchemeAsync(budgetId, ct);
            var totals = await lines.TotalsAsync(scheme, [week, .. ends.Select(d => d.AddDays(1))], today, ct);
            var moves = await MovesAsync(scheme, ct);
            var outlook = await OutlookAsync(scheme, totals, moves, today, ct);
            var plan = WeeklyPlanOf(scheme, items);
            var later = items.SelectMany(i => i.Schedule.Between(near.AddDays(1), until).Where(due => !settled.Contains((i.Id, due))).Select(due => (Due: due, As: scheme.OfItem(i, due))))
                .Where(o => o.As is { Cents: < 0, Counted.EnvelopeId: not null }).ToLookup(o => o.As!.Value.Counted.EnvelopeId!.Value, o => (o.Due, -o.As!.Value.Cents));
            foreach (var envelope in scheme.Envelopes.Where(e => ids.Contains(e.Id)))
            {
                var input = Input(envelope, scheme, totals, moves);
                var (planned, bills) = outlook.SetAside.GetValueOrDefault(envelope.Id, (0, []));
                courses[envelope.Id] = new(
                    input, Runs(envelope, scheme, week, week.AddDays(6)) ? EnvelopeLedger.Figures(input, week, week.AddDays(6), today).LeftCents : 0, planned,
                    [.. bills.Select(b => (b.Date, -b.Cents)), .. later[envelope.Id]], plan.IncomeCents == 0 && plan.ContributionsInCents == 0 ? null : plan.NotGivenAJobCents, starts);
            }
        }

        return courses;
    }

    /// <summary>What the set aside envelopes hold in the budget that spends from each account, those that are over left out. Accounts in none, or with nothing set aside, are absent.</summary>
    internal async Task<IReadOnlyDictionary<Guid, (Guid BudgetId, long Cents)>> SetAsideAsync(IReadOnlyCollection<Guid> accountIds, CancellationToken ct)
    {
        var found = new Dictionary<Guid, (Guid, long)>();
        if (accountIds.Count == 0) return found;
        var today = clock.Today();
        var week = await weekRule.WeekStartAsync(today, ct);
        foreach (var budget in (await lines.AccountsAsync(ct)).Where(a => accountIds.Contains(a.Key)).GroupBy(a => a.Value, a => a.Key))
        {
            // Without the row nobody has opened the budget, so there are no envelopes.
            if (!await db.Envelopes.AnyAsync(e => e.BudgetId == budget.Key && e.Kind == EnvelopeKind.SetAside, ct)) continue;
            var scheme = await SchemeAsync(budget.Key, ct);
            var totals = await lines.TotalsAsync(scheme, [week], today, ct);
            var moves = await MovesAsync(scheme, ct);
            var held = scheme.Envelopes.Where(e => e.Kind == EnvelopeKind.SetAside && Runs(e, scheme, week, week.AddDays(6)))
                .Sum(e => Math.Max(0, EnvelopeLedger.Figures(Input(e, scheme, totals, moves), week, week.AddDays(6), today).LeftCents));
            if (held <= 0) continue;
            foreach (var account in budget) found[account] = (budget.Key, held);
        }

        return found;
    }
}
