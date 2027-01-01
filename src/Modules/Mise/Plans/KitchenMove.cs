using Microsoft.EntityFrameworkCore;
using Mise.Server.Data;
using Mise.Server.Web;

namespace Mise.Server.Plans;

/// <summary>
/// The kitchen when the household moves (Foyer's ADR-0027). Only takeaway places that don't deliver to the new home are put away with the old one. The Coles store is asked for again and never
/// guessed: what was found in the old one is kept by its number, so it isn't shown as the new one's.
/// </summary>
internal sealed class KitchenMove(MiseDbContext db, ISettings settings) : IMovesHome
{
    public const string Room = "Takeaway";
    private const int LongestName = 80;

    public string Module => MiseModule.Id;

    public async Task<IReadOnlyList<MovingThing>> ThingsAsync(HomeMove move, CancellationToken ct)
    {
        var said = await db.MovingAnswersAsync(move, ct);
        var places = await db.TakeawayPlaces.AsNoTracking().OrderBy(p => p.NameKey).Select(p => new { p.Id, p.Name, p.Note }).ToListAsync(ct);
        return [.. places.Select(p => new MovingThing(p.Id.ToString(), p.Name, p.Note, Room, said.GetValueOrDefault(p.Id), Kept: true))];
    }

    public async Task SayAsync(HomeMove move, IReadOnlyDictionary<string, MovingWay> said, CancellationToken ct) => await db.SayMovingAsync(move, said, await db.TakeawayPlaces.Select(p => p.Id).ToListAsync(ct), ct);

    private static bool Leaves(MovingThing place) => place.Way is MovingWay.Stays or MovingWay.Gone;

    public async Task<MovingLook> LookAsync(HomeMove move, CancellationToken ct)
    {
        List<MovingChange> changes = [];
        if (settings.Get(MiseSettings.Coles)) changes.Add(new("Coles", "The store near you", "The same, until you choose", "Foyer doesn’t know which store is nearest."));
        if ((await ThingsAsync(move, ct)).Where(Leaves).Select(p => p.Name).ToList() is { Count: > 0 } left)
            changes.Add(new(left.Count == 1 ? "1 takeaway place" : $"{left.Count} takeaway places", "In your list", $"Kept under {move.From}", string.Join(", ", left) + "."));
        return new(changes, ["Recipes, the plan and the shopping list", "The freezer and the pantry"]);
    }

    public Task SwitchAsync(HomeMove move, CancellationToken ct) => db.ChangeOverAsync(move, async () =>
    {
        var left = (await ThingsAsync(move, ct)).Where(Leaves).Select(p => Guid.Parse(p.Id)).ToList();
        await db.TakeawayPlaces.Where(p => left.Contains(p.Id) && p.CreatedAt <= move.SwitchedAt).ExecuteUpdateAsync(p => p.SetProperty(x => x.LeftWith, move.Id), ct);
    }, ct);

    public Task TakeBackAsync(HomeMove move, CancellationToken ct) => db.PutBackAsync(move, async () =>
    {
        foreach (var place in await db.TakeawayPlaces.IgnoreQueryFilters([MiseDbContext.Here]).Where(p => p.LeftWith == move.Id).OrderBy(p => p.NameKey).ToListAsync(ct))
        {
            place.Name = await MovingParts.NameAgainAsync(place.Name, move.From, LongestName, name =>
            {
                var key = TakeawayRules.NameKey(name);
                return db.TakeawayPlaces.AnyAsync(p => p.NameKey == key, ct);
            });
            (place.NameKey, place.LeftWith) = (TakeawayRules.NameKey(place.Name), null);
            await db.SaveChangesAsync(ct);
        }
    }, ct);

    public Task<bool> HasMovedAsync(HomeMove move, CancellationToken ct) => db.HasMovedAsync(move, ct);

    public Task<IReadOnlyList<MovingNeed>> NeedsAsync(HomeMove move, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<MovingNeed>>(settings.Get(MiseSettings.Coles) ? [new("Your Coles", "Prices and stock are that store’s", KitchenSetup.Page + "#shop")] : []);

    public async Task<IReadOnlyList<LeftBehind>> LeftAsync(HomeMove move, System.Security.Claims.ClaimsPrincipal user, CancellationToken ct) =>
        [new("Takeaway places", [.. (await db.TakeawayPlaces.IgnoreQueryFilters([MiseDbContext.Here]).AsNoTracking().Where(p => p.LeftWith == move.Id).OrderBy(p => p.NameKey).ToListAsync(ct)).Select(p => new LeftThing(p.Name, p.Note))])];
}
