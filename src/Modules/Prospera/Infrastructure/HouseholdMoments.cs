using System.Security.Cryptography;
using System.Text;
using Prospera.Server.Data;

namespace Prospera.Server.Infrastructure;

/// <summary>When something was worked out: the household's version, the date it goes by, and what the home chose of every setting (<see cref="HomeChoices.InForce"/>).</summary>
public sealed record HouseholdMoment(string Version, DateOnly Today, string Choices)
{
    /// <summary>What's worked out at it is remembered by this.</summary>
    internal string Name => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{Version}\n{Today.DayNumber}\n{Choices}")));
}

/// <summary>Tells the pages whether anything has changed since they worked something out. It reads one number, and nothing of the household's.</summary>
public sealed class HouseholdMoments(IServiceScopeFactory scopes, HouseholdClock clock, HomeChoices home)
{
    public async Task<HouseholdMoment> NowAsync(CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        return new(await HouseholdVersion.ReadAsync(scope.ServiceProvider.GetRequiredService<ProsperaDbContext>(), ct), clock.Today(), home.InForce());
    }
}
