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

    /// <summary>
    /// All the shifts in force for a kind of account added up. On a rate that was set, only those dated after it count.
    /// </summary>
    public static Shifted ShiftOn(this IReadOnlyList<RateShift>? shifts, DateOnly date, RateScope scope, RateStep? on)
    {
        var total = default(Shifted);
        for (var i = 0; i < (shifts?.Count ?? 0); i++)
        {
            var shift = shifts![i];
            if (shift.From > date || (on is { IsSet: true } && shift.From <= on.From) || (shift.Scope != scope && shift.Scope != RateScope.Both)) continue;
            total = total with { DeltaBp = total.DeltaBp + shift.DeltaBp };
            if (shift.ChangeId is not null && !(shift.From < total.From)) total = total with { From = shift.From, ChangeId = shift.ChangeId };
        }

        return total;
    }
}

/// <summary>Rate shifts added up, with the date and id of the latest that a scenario change made.</summary>
internal readonly record struct Shifted(int DeltaBp, DateOnly? From, Guid? ChangeId);
