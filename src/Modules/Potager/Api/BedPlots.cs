using Microsoft.EntityFrameworkCore;
using Potager.Contracts.Garden.V1;
using Potager.Data;
using Potager.Rules;

namespace Potager.Api;

/// <summary>Whereabouts in a bed things are, and where there's room.</summary>
internal static class BedPlots
{
    public static bool Round(this BedEntity bed) => bed.Shape == (short)BedShape.Round;

    /// <summary>None for a bed nobody has measured.</summary>
    public static IEnumerable<FreeSpace> Free(BedEntity bed, IEnumerable<PlantingEntity> growing, AreaNames areas, (int X, int Y)? spot = null)
    {
        if (bed is not { WidthCm: { } width, LengthCm: { } length }) return [];
        var taken = bed.Round() ? growing.Select(_ => new Plot(0, 0, width, length)) : growing.Select(p => p.Plot).OfType<Plot>();
        return ClearSpace.In(width, length, bed.Round(), taken).OrderByDescending(p => spot is { } s && p.Holds(s.X, s.Y))
            .Select(p => new FreeSpace { BedId = bed.Id.ToString(), BedName = bed.Name, AreaName = areas.Of(bed), Patch = ToContract(p), Where = ClearSpace.Where(p, width, length, areas.Up(bed)) });
    }

    public static string Where(PlantingEntity p, AreaNames areas) => p is { Plot: { } plot, Bed: { WidthCm: { } width, LengthCm: { } length } bed } ? ClearSpace.Where(plot, width, length, areas.Up(bed)) : "";

    public static Patch ToContract(Plot p) => new() { XCm = p.X, YCm = p.Y, WidthCm = p.Width, LengthCm = p.Length };

    /// <summary>What's worth knowing about each that's growing: which others its place lies over.</summary>
    public static async Task<ILookup<Guid, string>> WarningsAsync(PotagerDbContext db, IEnumerable<PlantingEntity> plantings, CancellationToken ct)
    {
        PlantingEntity[] placed = [.. plantings.Where(p => p is { FinishedOn: null, Plot: not null, BedId: not null })];
        if (placed.Length == 0) return Array.Empty<PlantingEntity>().ToLookup(p => p.Id, _ => "");
        Guid?[] beds = [.. placed.Select(p => p.BedId).Distinct()];
        var there = (await db.Plantings.AsNoTracking().Include(p => p.Plant).Where(p => p.FinishedOn == null && beds.Contains(p.BedId) && p.PlotXCm != null).OrderBy(p => p.StartedOn).ThenBy(p => p.Id).ToListAsync(ct)).ToLookup(p => p.BedId);
        return placed.Select(p => (p.Id, Over: there[p.BedId].Where(o => o.Id != p.Id && o.Plot!.Value.Overlaps(p.Plot!.Value)).Select(o => JobRules.Name(o.Plant.Name)).Distinct().ToList()))
            .Where(p => p.Over.Count > 0).ToLookup(p => p.Id, p => $"This overlaps the {(p.Over.Count == 1 ? p.Over[0] : string.Join(", ", p.Over[..^1]) + " and the " + p.Over[^1])}.");
    }
}
