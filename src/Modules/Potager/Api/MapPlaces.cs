using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Potager.Contracts.Garden.V1;
using Potager.Data;
using Potager.Rules;

namespace Potager.Api;

/// <summary>Where beds are on the map, and the changes to it that can be undone. Every change holds the areas, when it needs them, and then the bed.</summary>
internal static class MapPlaces
{
    /// <summary>The areas as they are until this is saved: none is made smaller or removed meanwhile.</summary>
    public static async Task<IReadOnlyList<AreaEntity>> AreasAsync(PotagerDbContext db, CancellationToken ct) => await db.Areas.OrderBy(a => a.Id).ForShare().AsNoTracking().ToListAsync(ct);

    /// <summary>A bed to change, held until it's saved, and still as it was when it was read.</summary>
    public static async Task<BedEntity> HeldAsync(PotagerDbContext db, Guid id, string revision, string changed, CancellationToken ct)
    {
        var bed = await db.Beds.Where(b => b.Id == id).ForUpdate().FirstOrDefaultAsync(ct) ?? throw Rpc.NotFound("Bed");
        if (revision.Length > 0 && revision != Revisions.Of(bed.UpdatedAt)) Problems.Throw("revision", changed);
        return bed;
    }

    /// <summary>A revision nothing has had, however close together two changes are.</summary>
    public static DateTimeOffset After(DateTimeOffset before, DateTimeOffset now) => Revisions.At(now) is var at && at > before ? at : before.AddMicroseconds(1);

    /// <summary>What's said of a bed's shape, size and place over what it was. Zero and unspecified are as they were; a placement is as said.</summary>
    public static BedPlace Read(Problems problems, string its, BedPlace was, BedShape shape, int width, int length, Placement? at, IReadOnlyList<AreaEntity> areas)
    {
        problems.Check(Enum.IsDefined(shape), its + "shape", "Choose a rectangle or round.");
        var kept = shape == BedShape.Unspecified ? was.Shape : (short)shape;
        var (wide, @long) = (width == 0 ? was.WidthCm : width, length == 0 ? was.LengthCm : length);
        if (kept == (short)BedShape.Round) @long = wide = width == 0 && length != 0 ? length : wide;
        foreach (var (cm, field) in ((int?, string)[])[(wide, "width_cm"), (@long, "length_cm")])
        {
            if (cm is { } c) problems.Check(c is >= MapGeometry.LeastBed and <= MapGeometry.MostBed, its + field, "Between 10 cm and 50 m.");
            else if (at is not null || wide is not null || @long is not null) problems.Add(its + field, "Measure it, in metres.");
        }

        if (at is null) return new(kept, wide, @long, was.AreaId, was.XCm, was.YCm, was.TurnDeg);
        var area = at.AreaId.Length > 0 ? areas.FirstOrDefault(a => a.Id.ToString() == at.AreaId) : areas.Count == 1 ? areas[0] : areas.FirstOrDefault(a => a.Id == was.AreaId);
        if (area is null)
        {
            if (areas.Count == 0) problems.Add("placement", "Say how big the garden is first.");
            else problems.Add("placement.area_id", at.AreaId.Length > 0 ? "That area isn't there any more." : "Say which area.");
            return was;
        }

        problems.Check(at.XCm >= 0 && at.XCm <= area.WidthCm, "placement.x_cm", $"Its middle has to be on the map: 0 to {Metres(area.WidthCm)} m across.");
        problems.Check(at.YCm >= 0 && at.YCm <= area.LengthCm, "placement.y_cm", $"Its middle has to be on the map: 0 to {Metres(area.LengthCm)} m down.");
        problems.Check(at.TurnDeg is >= 0 and < 360, "placement.turn_deg", "Between 0 and 359 degrees.");
        return new(kept, wide, @long, area.Id, at.XCm, at.YCm, (short)Math.Clamp(at.TurnDeg, 0, 359));
    }

    private static string Metres(int cm) => (cm / 100m).ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>Remembers how a bed was, for whoever changed it. Someone Foyer doesn't know yet can't undo.</summary>
    /// <param name="together">How many are being added at once: all of them can be undone, however few the home remembers.</param>
    /// <returns>What to undo it by.</returns>
    public static async Task<string> RememberAsync(PotagerDbContext db, ISettings settings, BedEntity bed, DateTimeOffset from, BedPlace was, Guid? who, DateTimeOffset now, CancellationToken ct, bool added = false, int together = 1)
    {
        if (who is not { } person) return "";
        var move = new MapMoveEntity { Id = Guid.CreateVersion7(), BedId = bed.Id, MovedBy = person, MovedAt = now, Added = added, Before = was, FromRevision = from, MadeRevision = bed.UpdatedAt };
        db.MapMoves.Add(move);
        await db.SaveChangesAsync(ct);
        var (old, most) = (now.AddDays(-settings.Get(GardenSettings.MapUndoFor)), settings.Get(GardenSettings.MapUndo));
        await db.MapMoves.Where(m => m.MovedAt < old).ExecuteDeleteAsync(ct);
        await db.MapMoves.Where(m => m.MovedBy == person && !db.MapMoves.Where(o => o.MovedBy == person).OrderByDescending(o => o.MovedAt).ThenByDescending(o => o.Id).Take(Math.Max(most, together)).Select(o => o.Id).Contains(m.Id)).ExecuteDeleteAsync(ct);
        return move.Id.ToString();
    }

    /// <summary>What was changed before this can still be undone: the bed is where that left it.</summary>
    public static Task CarryAsync(PotagerDbContext db, BedEntity bed, DateTimeOffset before, CancellationToken ct) =>
        db.MapMoves.Where(m => m.BedId == bed.Id && m.MadeRevision == before).ExecuteUpdateAsync(s => s.SetProperty(m => m.MadeRevision, bed.UpdatedAt), ct);

    /// <summary>Something has been said of it since it was drawn, which undoing that would lose. Its moves can still be undone.</summary>
    public static Task KeepAsync(PotagerDbContext db, BedEntity bed, CancellationToken ct) =>
        db.MapMoves.Where(m => m.BedId == bed.Id && m.Added).ExecuteUpdateAsync(s => s.SetProperty(m => m.FromRevision, DateTimeOffset.UnixEpoch), ct);

    public static bool IsKept(MapMoveEntity move) => move.Added && move.FromRevision == DateTimeOffset.UnixEpoch;
}

/// <summary>The garden's areas in their order, for what goes across them.</summary>
internal sealed record AreaNames(IReadOnlyList<AreaEntity> All)
{
    private AreaEntity? Its(BedEntity? bed) => bed?.AreaId is { } its ? All.FirstOrDefault(a => a.Id == its) : null;

    /// <summary>What a bed's is called. Empty with only one: there's nothing to tell apart.</summary>
    public string Of(BedEntity? bed) => All.Count > 1 ? Its(bed)?.Name ?? "" : "";
    public string Of(Guid? area) => All.Count > 1 ? All.FirstOrDefault(a => a.Id == area)?.Name ?? "" : "";

    /// <summary>The bearing a bed's top edge faces. Null for one that isn't on a map.</summary>
    public int? Up(BedEntity bed) => Its(bed) is { } area && bed.TurnDeg is { } turn ? (area.NorthDeg + turn) % 360 : null;

    public static async Task<AreaNames> ReadAsync(PotagerDbContext db, CancellationToken ct) => new(await db.Areas.AsNoTracking().OrderBy(a => a.AddedAt).ThenBy(a => a.Id).ToListAsync(ct));
}
