using Foyer.Host.Data;

namespace Foyer.Host.Connections;

/// <summary>Which calendars are whose service's. One from the web has an address; the others are told apart by what their source ids begin with.</summary>
internal static class CalendarSources
{
    public static IQueryable<CalendarEntity> ComingFrom(this IQueryable<CalendarEntity> calendars, string service) => service == ConnectionStore.Google
        ? calendars.Where(c => c.Address == null && c.SourceId.StartsWith(ConnectionStore.GooglePrefix))
        : calendars.Where(c => c.Address == null && !c.SourceId.StartsWith(ConnectionStore.GooglePrefix));

    /// <summary>Those from the web, and those whose owner is still connected to where they're from: what they can no longer see to is never on show.</summary>
    public static IQueryable<CalendarEntity> Reachable(this HomeDbContext db) => db.Calendars.Where(c => c.Address != null
        || db.Connections.Any(x => x.PersonId == c.PersonId && x.Service == (c.SourceId.StartsWith(ConnectionStore.GooglePrefix) ? ConnectionStore.Google : ConnectionStore.Microsoft365)));
}
