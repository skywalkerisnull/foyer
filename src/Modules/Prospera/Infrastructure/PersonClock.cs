namespace Prospera.Server.Infrastructure;

/// <summary>
/// The date where whoever is asking is. It decides the words about a due date, the date a form starts with and how late a date may be entered, and nothing
/// else: every figure goes by <see cref="HouseholdClock"/>. What it says is one person's, so it's never kept with anything both people are given.
/// </summary>
public sealed class PersonClock(HouseholdClock household, IZones zones, IHttpContextAccessor accessor)
{
    private TimeZoneInfo? zone;

    /// <summary>Finds their zone. Every page has it done before it runs, so a page only needs <see cref="Today"/>.</summary>
    public async Task FindAsync(CancellationToken ct) => zone ??= accessor.HttpContext?.User is { } user ? await zones.OfAsync(user, ct) : zones.Home;

    /// <summary>Their date; the household's until <see cref="FindAsync"/> has been asked.</summary>
    public DateOnly Today => zone is { } own ? household.TodayIn(own) : household.Today();

    /// <summary>The last date that can have happened already: today for them or at home, whichever is later.</summary>
    public async Task<DateOnly> LatestAsync(CancellationToken ct)
    {
        await FindAsync(ct);
        var (own, home) = (Today, household.Today());
        return own > home ? own : home;
    }

    /// <summary>The date that says how a bill's due date reads: where the bill is, when it has a zone of its own, otherwise theirs.</summary>
    /// <param name="billZone">The zone's name; empty for none, and one the system no longer knows counts as none.</param>
    public DateOnly TodayFor(string billZone) => billZone.Length > 0 && TimeZoneInfo.TryFindSystemTimeZoneById(billZone, out var there) ? household.TodayIn(there) : Today;
}
