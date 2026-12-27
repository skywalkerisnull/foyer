using System.Security.Claims;

namespace Foyer;

/// <summary>
/// Which clock to go by. Moments are kept in UTC; these say how to show one and what a day or a time someone gives means. A person's own
/// zone is what they chose, else where their browser last was, else the household's.
/// </summary>
/// <remarks>
/// A person's own is for when something happened or falls due for them. What happens in the house (dinner, watering, a school run) goes
/// by <see cref="Home"/> whoever looks. A date someone gives without a time stays that date and is never moved to another zone.
/// </remarks>
public interface IZones
{
    /// <summary>The household's (<c>Home:TimeZone</c>). It can change while Foyer runs, so it's asked for each time.</summary>
    TimeZoneInfo Home { get; }

    Task<TimeZoneInfo> OfAsync(ClaimsPrincipal user, CancellationToken ct = default);

    /// <summary>By their sign-in's subject, for work done while they aren't there, such as a reminder.</summary>
    Task<TimeZoneInfo> OfAsync(string subject, CancellationToken ct = default);
}
