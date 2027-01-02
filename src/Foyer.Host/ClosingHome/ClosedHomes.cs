using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Parts;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.ClosingHome;

/// <param name="DeletesAt">None for one that was closed while homes weren't deleted here.</param>
/// <param name="IsDeleted">It's marked: it's being deleted or has been, and can't be opened again.</param>
internal sealed record ClosedHome(DateTimeOffset At, string By, DateTimeOffset? DeletesAt, bool IsDeleted);

/// <summary>Which homes are closed or deleted (ADR-0028, section 11), asked of the database as often as which parts are on, and kept in between: every request goes by it.</summary>
internal sealed class ClosedHomes
{
    private readonly IServiceScopeFactory scopes;
    private readonly KeptAnswer<Dictionary<Guid, ClosedHome>> kept;

    public ClosedHomes(IServiceScopeFactory scopes, ISettings settings, TimeProvider clock)
    {
        this.scopes = scopes;
        kept = new(clock, () => PartsStore.LagOf(settings), () => settings.Get(ServerSettings.PartsMakeDo), ReadAsync);
    }

    /// <summary>Null for one that's open.</summary>
    public async Task<ClosedHome?> OfAsync(Guid home, CancellationToken ct) => (await kept.GetAsync(ct)).GetValueOrDefault(home);

    /// <summary>Something was just changed here.</summary>
    public void Forget() => kept.Forget();

    private async Task<Dictionary<Guid, ClosedHome>> ReadAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HomeDbContext>();
        var closed = await db.Households.AsNoTracking().Where(h => h.ClosedAt != null).ToDictionaryAsync(h => h.Id, h => new ClosedHome(h.ClosedAt!.Value, h.ClosedBy ?? "", h.DeletesAt, false), ct);
        foreach (var gone in await db.DeletedHomes.AsNoTracking().ToListAsync(ct)) closed[gone.Home] = new(gone.At, "", gone.At, true);
        return closed;
    }
}
