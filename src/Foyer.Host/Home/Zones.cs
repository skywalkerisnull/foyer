using System.Security.Claims;
using Foyer.Host.Parts;

namespace Foyer.Host.Home;

/// <summary>People's zones, read with what they may open and kept as long.</summary>
internal sealed class Zones(PartsStore parts, SettingsReader settings) : IZones
{
    public TimeZoneInfo Home => Find(settings.Get(HomeSettings.TimeZone)) ?? Find("Australia/Brisbane") ?? TimeZoneInfo.Utc;

    public Task<TimeZoneInfo> OfAsync(ClaimsPrincipal user, CancellationToken ct = default) =>
        PeopleRules.Read(user) is { } signIn ? OfAsync(signIn.Subject, ct) : Task.FromResult(Home);

    public async Task<TimeZoneInfo> OfAsync(string subject, CancellationToken ct = default)
    {
        try
        {
            return Of(settings.Work(HomeSettings.TimeZone, Whom.Person(subject)), await parts.ZoneAsync(subject, ct));
        }
        catch (PartsUnknownException)
        {
            return Of(settings.Work(HomeSettings.TimeZone, Whom.Person(subject)), null);
        }
    }

    /// <summary>What they chose, else where their browser last was, else the home's. Where the home's is fixed for everyone, it's that.</summary>
    /// <param name="chosen">What's in force for them of the setting.</param>
    public static TimeZoneInfo Of(Worked chosen, string? device) =>
        (chosen.Of == From.Person || chosen.Locked is not null ? null : Find(device)) ?? Find(chosen.Value) ?? Find(HomeSettings.TimeZone.Usual) ?? TimeZoneInfo.Utc;

    public static TimeZoneInfo? Find(string? id) => id is { Length: > 0 } && TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone) ? zone : null;

    /// <summary>"2 hours behind home", or null when their clocks agree just now.</summary>
    public static string? Differs(TimeZoneInfo zone, TimeZoneInfo home, DateTimeOffset now)
    {
        var by = zone.GetUtcOffset(now) - home.GetUtcOffset(now);
        if (by == TimeSpan.Zero) return null;
        var (hours, minutes) = (Math.Abs((int)by.TotalHours), Math.Abs(by.Minutes));
        var words = new[] { hours == 0 ? "" : hours == 1 ? "1 hour" : $"{hours} hours", minutes == 0 ? "" : $"{minutes} minutes" }.Where(w => w.Length > 0);
        return $"{string.Join(" ", words)} {(by > TimeSpan.Zero ? "ahead of" : "behind")} home";
    }

    /// <summary>"America/New_York" as a place: "New York".</summary>
    public static string Place(string id) => id[(id.LastIndexOf('/') + 1)..].Replace('_', ' ');
}
