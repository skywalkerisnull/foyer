using Prospera.Server.Data;

namespace Prospera.Server.Infrastructure;

/// <summary>When something was worked out: the household's version, and the date it goes by.</summary>
public sealed record HouseholdMoment(string Version, DateOnly Today);

/// <summary>Tells the pages whether anything has changed since they worked something out. It reads one number, and nothing of the household's.</summary>
public sealed class HouseholdMoments(IServiceScopeFactory scopes, HouseholdClock clock)
{
    public async Task<HouseholdMoment> NowAsync(CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        return new(await HouseholdVersion.ReadAsync(scope.ServiceProvider.GetRequiredService<ProsperaDbContext>(), ct), clock.Today());
    }
}
