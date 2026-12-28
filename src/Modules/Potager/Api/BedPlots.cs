using Microsoft.EntityFrameworkCore;
using Potager.Contracts.Garden.V1;
using Potager.Data;
using Potager.Rules;

namespace Potager.Api;

/// <summary>Whereabouts in a bed things are, and where there's room.</summary>
internal static class BedPlots
{
    public static bool Round(this BedEntity bed) => bed.Shape == (short)BedShape.Round;

    /// <summary>The bearing its top edge faces. Null for one that isn't on the map.</summary>
    private static int? Up(BedEntity bed, GardenEntity? garden) => garden is not null && bed.TurnDeg is { } turn ? (garden.NorthDeg + turn) % 360 : null;

    /// <summary>None for a bed nobody has measured.</summary>
    public static IEnumerable<FreeSpace> Free(BedEntity bed, IEnumerable<PlantingEntity> growing, GardenEntity? garden, (int X, int Y)? spot = null)
    {
        if (bed is not { WidthCm: { } width, LengthCm: { } length }) return [];
        var taken = bed.Round() ? growing.Select(_ => new Plot(0, 0, width, length)) : growing.Select(p => p.Area).OfType<Plot>();
        return ClearSpace.In(width, length, bed.Round(), taken).OrderByDescending(p => spot is { } s && p.Holds(s.X, s.Y))
            .Select(p => new FreeSpace { BedId = bed.Id.ToString(), BedName = bed.Name, Area = ToContract(p), Where = ClearSpace.Where(p, width, length, Up(bed, garden)) });
    }

    public static string Where(PlantingEntity p, GardenEntity? garden) => p is { Area: { } area, Bed: { WidthCm: { } width, LengthCm: { } length } bed } ? ClearSpace.Where(area, width, length, Up(bed, garden)) : "";

    public static Area ToContract(Plot p) => new() { XCm = p.X, YCm = p.Y, WidthCm = p.Width, LengthCm = p.Length };

    /// <summary>What's worth knowing about each that's growing: which others its place lies over.</summary>
    public static async Task<ILookup<Guid, string>> WarningsAsync(PotagerDbContext db, IEnumerable<PlantingEntity> plantings, CancellationToken ct)
    {
        PlantingEntity[] placed = [.. plantings.Where(p => p is { FinishedOn: null, Area: not null, BedId: not null })];
        if (placed.Length == 0) return Array.Empty<PlantingEntity>().ToLookup(p => p.Id, _ => "");
        Guid?[] beds = [.. placed.Select(p => p.BedId).Distinct()];
        var there = (await db.Plantings.AsNoTracking().Include(p => p.Plant).Where(p => p.FinishedOn == null && beds.Contains(p.BedId) && p.AreaXCm != null).OrderBy(p => p.StartedOn).ThenBy(p => p.Id).ToListAsync(ct)).ToLookup(p => p.BedId);
        return placed.Select(p => (p.Id, Over: there[p.BedId].Where(o => o.Id != p.Id && o.Area!.Value.Overlaps(p.Area!.Value)).Select(o => JobRules.Name(o.Plant.Name)).Distinct().ToList()))
            .Where(p => p.Over.Count > 0).ToLookup(p => p.Id, p => $"This overlaps the {(p.Over.Count == 1 ? p.Over[0] : string.Join(", ", p.Over[..^1]) + " and the " + p.Over[^1])}.");
    }
}
