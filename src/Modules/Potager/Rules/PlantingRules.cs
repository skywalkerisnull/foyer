namespace Potager.Rules;

/// <summary>When something in the ground is ready, and what may be said of its dates.</summary>
public static class PlantingRules
{
    /// <summary>How long after picking before it's worth looking again.</summary>
    public const int PickAgainAfter = 7;

    /// <summary>How long ahead "harvest soon" is.</summary>
    public const int Soon = 7;

    /// <summary>The first day it could be ready: from the soonest its plant is known to take. Null when that isn't known.</summary>
    public static DateOnly? ExpectedReady(DateOnly started, int? soonestDays) => soonestDays is > 0 and var days ? started.AddDays(days) : null;

    public static bool IsReady(DateOnly? readyOn, DateOnly? finishedOn, DateOnly today) => finishedOn is null && readyOn <= today;

    /// <summary>What's wrong with a planting's dates, by field.</summary>
    public static IEnumerable<(string Field, string Says)> Check(DateOnly started, DateOnly? ready, DateOnly? finished, DateOnly today)
    {
        if (started > today) yield return ("started_on", "That day hasn't come yet.");
        if (ready < started) yield return ("ready_on", "It can't be ready before it went in.");
        if (finished < started) yield return ("finished_on", "It can't be finished before it went in.");
        else if (finished > today) yield return ("finished_on", "That day hasn't come yet.");
    }
}
