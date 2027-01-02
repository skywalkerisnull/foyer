using System.Security.Claims;
using Foyer.Host.Accounts;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Parts;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Auth;

/// <summary>
/// Which sessions of Foyer's own accounts have ended, in every container: a cookie or a token given under one is refused in a second or two, and not when its ten minutes are over. Asked at a request and kept
/// for a moment, as <see cref="PartsStore"/> does, so a quiet Foyer asks nothing. With another provider nothing here is asked at all.
/// </summary>
internal sealed class EndedSessions(IServiceScopeFactory scopes, ISettings settings, IConfiguration configuration, TimeProvider clock, ILogger<EndedSessions> log)
{
    /// <summary>Longer than anything given under a session is good by itself: then the provider is asked, and says that it has ended.</summary>
    private static readonly TimeSpan Lasts = TimeSpan.FromHours(1.5);

    private readonly bool isHere = FoyerAuthOptions.IsOwnProvider(configuration);
    private readonly KeptAnswer<HashSet<Guid>> kept = new(clock, () => PartsStore.LagOf(settings), () => settings.Get(ServerSettings.PartsMakeDo), async ct =>
    {
        await using var scope = scopes.CreateAsyncScope();
        var now = clock.GetUtcNow();
        return [.. await scope.ServiceProvider.GetRequiredService<HomeDbContext>().EndedSessions.Where(s => s.EndsAt > now).Select(s => s.Id).ToListAsync(ct)];
    });

    /// <summary>Whether this cookie or token was given under one that has ended.</summary>
    public async Task<bool> HasAsync(ClaimsPrincipal? who, CancellationToken ct)
    {
        if (!isHere || AccountSessions.Id(who) is not { } id) return false;
        try
        {
            return (await kept.GetAsync(ct)).Contains(id);
        }
        catch (PartsUnknownException)
        {
            // The database doesn't answer. What was given is good for its ten minutes.
            return false;
        }
    }

    /// <summary>They've ended. To be called once that's saved, as this is another connection. When it fails, they're out at their next renewal.</summary>
    public async Task SayAsync(IReadOnlyCollection<Guid> ended)
    {
        if (ended.Count == 0) return;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var (db, now) = (scope.ServiceProvider.GetRequiredService<HomeDbContext>(), clock.GetUtcNow());
            await db.EndedSessions.Where(s => s.EndsAt <= now).ExecuteDeleteAsync(CancellationToken.None);
            await db.InsertAllMissingAsync(ended.Select(id => new EndedSessionEntity { Id = id, EndsAt = now + Lasts }), CancellationToken.None);
        }
        catch (Exception e) when (e is Npgsql.NpgsqlException or TimeoutException or DbUpdateException)
        {
            log.LogWarning(e, "That a session has ended couldn't be passed on. It's over within ten minutes all the same.");
        }

        kept.Forget();
    }

    /// <summary>They stand again after all.</summary>
    public async Task TakeBackAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<HomeDbContext>().EndedSessions.Where(s => ids.Contains(s.Id)).ExecuteDeleteAsync(ct);
        kept.Forget();
    }
}
