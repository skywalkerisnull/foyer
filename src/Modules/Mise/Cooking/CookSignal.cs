using System.Globalization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Mise.Server.Data;
using Npgsql;

namespace Mise.Server.Cooking;

/// <summary>
/// Tells the other containers of a cook or a kitchen timer that changed, so the pages open in them hear of it as well (docs/design/homes-apart.md, step 13). Between them goes what a page is told: a session's random id and
/// its version, or the timers' stamp.
/// </summary>
public sealed class CookSignal(NpgsqlDataSource data, IHubContext<CookHub> hub, ILivePages open, IServiceScopeFactory scopes, ILogger<CookSignal> log) : ContainersSignal(data, "mise_cooking", log)
{
    private const string Session = "cook", Timers = "timers";

    public Task ChangedAsync(Guid id, long version) => SayAsync(Written(Session, id, version));
    public Task TimersChangedAsync(Guid? session, long stamp) => SayAsync(Written(Timers, session, stamp));

    public static string Written(string what, Guid? id, long number) => string.Create(CultureInfo.InvariantCulture, $"{what}.{id:N}.{number}");

    public static (string What, Guid? Id, long Number)? Written(string said) =>
        said.Split('.') is [Session or Timers, var id, var number] parts && long.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var at)
            ? Guid.TryParseExact(id, "N", out var one) ? (parts[0], one, at) : id.Length == 0 && parts[0] == Timers ? (Timers, null, at) : null : null;

    protected override async Task HeardAsync(Guid? home, string what)
    {
        if (home is { } changed && Written(what) is var (kind, id, number))
        {
            using var _ = CurrentHome.Be(changed);
            if (kind == Timers) await CookSessionNotifier.TellTimersAsync(hub, id, number, log);
            else await CookSessionNotifier.TellAsync(hub, id!.Value, number, log);
            return;
        }

        // Anything may have changed while nobody listened. A page that's up to date does nothing with what it's told.
        foreach (var one in open.Homes)
        {
            using var _ = CurrentHome.Be(one);
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<MiseDbContext>();
            var ago = DateTimeOffset.UtcNow.AddDays(-1);
            foreach (var session in await db.CookSessions.AsNoTracking().Where(s => s.State == CookSessionEntity.Active || s.FinishedAt > ago).Select(s => new { s.Id, s.Version }).ToListAsync())
                await CookSessionNotifier.TellAsync(hub, session.Id, session.Version, log);
            if (await db.KitchenTimers.MaxAsync(t => (DateTimeOffset?)t.UpdatedAt) is { } at) await CookSessionNotifier.TellTimersAsync(hub, null, KitchenTimers.Stamp(at), log);
        }
    }
}
