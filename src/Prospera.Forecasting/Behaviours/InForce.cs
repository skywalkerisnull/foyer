namespace Prospera.Forecasting.Behaviours;

/// <summary>What applies on a date, from lists of things that apply from one. The lists may be in any order.</summary>
internal static class InForceExtensions
{
    /// <summary>The latest one that has begun, or null. Of two from the same date, the later in the list.</summary>
    public static T? InForce<T>(this IReadOnlyList<T>? list, DateOnly date, Func<T, DateOnly> from) where T : class
    {
        T? found = null;
        for (var i = 0; i < (list?.Count ?? 0); i++)
        {
            var one = list![i];
            if (from(one) <= date && (found is null || from(one) >= from(found))) found = one;
        }

        return found;
    }

    /// <summary>The rate on a date. Before the first step, that step's; null when there are none.</summary>
    public static RateStep? RateOn(this IReadOnlyList<RateStep> steps, DateOnly date) =>
        steps.InForce(date, s => s.From) ?? steps.MinBy(s => s.From);

    /// <summary>All the shifts in force for a kind of account added up, and the latest one's date and change.</summary>
    public static (int DeltaBp, DateOnly? From, Guid? ChangeId) ShiftOn(this IReadOnlyList<RateShift>? shifts, DateOnly date, RateScope scope)
    {
        (int DeltaBp, DateOnly? From, Guid? ChangeId) total = default;
        for (var i = 0; i < (shifts?.Count ?? 0); i++)
        {
            var shift = shifts![i];
            if (shift.From > date || (shift.Scope != scope && shift.Scope != RateScope.Both)) continue;
            total.DeltaBp += shift.DeltaBp;
            if (shift.ChangeId is not null && !(shift.From < total.From)) (total.From, total.ChangeId) = (shift.From, shift.ChangeId);
        }

        return total;
    }
}
