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

    /// <summary>What was in the ground that day. What was finished on it had gone, as today's has.</summary>
    public static IQueryable<PlantingEntity> InOn(this IQueryable<PlantingEntity> plantings, DateOnly day) => plantings.Where(p => p.StartedOn <= day && (p.FinishedOn == null || p.FinishedOn > day));

    /// <summary>What's finished, for the rotation.</summary>
    public static IEnumerable<Grown> Grown(IEnumerable<PlantingEntity> plantings) => plantings.Where(p => p.FinishedOn is not null).Select(p => new Grown((Family)p.Plant.Family, p.Plant.Name, p.StartedOn, p.FinishedOn!.Value, p.Area));

    /// <summary>What's worth knowing about each that's growing: which others its place lies over, and whether its family was there too lately.</summary>
    public static async Task<ILookup<Guid, string>> WarningsAsync(PotagerDbContext db, IEnumerable<PlantingEntity> plantings, CancellationToken ct)
    {
        PlantingEntity[] growing = [.. plantings.Where(p => p is { FinishedOn: null, BedId: not null })];
        if (growing.Length == 0) return Array.Empty<PlantingEntity>().ToLookup(p => p.Id, _ => "");
        Guid?[] beds = [.. growing.Select(p => p.BedId).Distinct()];
        var there = (await db.Plantings.AsNoTracking().Include(p => p.Plant).Where(p => beds.Contains(p.BedId)).OrderBy(p => p.StartedOn).ThenBy(p => p.Id).ToListAsync(ct)).ToLookup(p => p.BedId);
        return growing.SelectMany(p => About(p, [.. there[p.BedId]]).Select(says => (p.Id, says))).ToLookup(p => p.Id, p => p.says);
    }

    private static IEnumerable<string> About(PlantingEntity p, PlantingEntity[] there)
    {
        var over = p.Area is not { } area ? [] : there.Where(o => o.Id != p.Id && o.FinishedOn is null && o.Area?.Overlaps(area) == true).Select(o => JobRules.Name(o.Plant.Name)).Distinct().ToList();
        if (over.Count > 0) yield return $"This overlaps the {(over.Count == 1 ? over[0] : string.Join(", ", over[..^1]) + " and the " + over[^1])}.";
        if (Rotation.In((BedKind)p.Bed!.Kind) && Rotation.Before((Family)p.Plant.Family, p.StartedOn, p.Area, Grown(there)) is { } before) yield return Rotation.Says(before);
    }
}
