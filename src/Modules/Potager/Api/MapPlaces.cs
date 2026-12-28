using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Potager.Contracts.Garden.V1;
using Potager.Data;
using Potager.Rules;

namespace Potager.Api;

/// <summary>Where beds are on the map, and the changes to it that can be undone. Every change holds the garden's row, when it needs it, and then the bed's.</summary>
internal static class MapPlaces
{
    private const int Remembered = 20;
    public static readonly TimeSpan Undoable = TimeSpan.FromDays(1);

    /// <summary>The garden as it is until this is saved: it can't be made smaller meanwhile. Null when nobody has said how big it is.</summary>
    public static Task<GardenEntity?> GardenAsync(PotagerDbContext db, CancellationToken ct) => db.Garden.FromSql($"SELECT * FROM potager.garden FOR SHARE").AsNoTracking().FirstOrDefaultAsync(ct);

    /// <summary>A bed to change, held until it's saved, and still as it was when it was read.</summary>
    public static async Task<BedEntity> HeldAsync(PotagerDbContext db, Guid id, string revision, string changed, CancellationToken ct)
    {
        var bed = await db.Beds.FromSql($"SELECT * FROM potager.beds WHERE id = {id} FOR UPDATE").FirstOrDefaultAsync(ct) ?? throw Rpc.NotFound("Bed");
        if (revision.Length > 0 && revision != Revisions.Of(bed.UpdatedAt)) Problems.Throw("revision", changed);
        return bed;
    }

    /// <summary>A revision nothing has had, however close together two changes are.</summary>
    public static DateTimeOffset After(DateTimeOffset before, DateTimeOffset now) => Revisions.At(now) is var at && at > before ? at : before.AddMicroseconds(1);

    /// <summary>What's said of a bed's shape, size and place over what it was. Zero and unspecified are as they were; a placement is as said.</summary>
    public static BedPlace Read(Problems problems, string its, BedPlace was, BedShape shape, int width, int length, Placement? at, GardenEntity? garden)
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

        if (at is null) return new(kept, wide, @long, was.XCm, was.YCm, was.TurnDeg);
        if (garden is null)
        {
            problems.Add("placement", "Say how big the garden is first.");
            return was;
        }

        problems.Check(at.XCm >= 0 && at.XCm <= garden.WidthCm, "placement.x_cm", $"Its middle has to be in the garden: 0 to {Metres(garden.WidthCm)} m across.");
        problems.Check(at.YCm >= 0 && at.YCm <= garden.LengthCm, "placement.y_cm", $"Its middle has to be in the garden: 0 to {Metres(garden.LengthCm)} m down.");
        problems.Check(at.TurnDeg is >= 0 and < 360 && at.TurnDeg % MapGeometry.TurnStep == 0, "placement.turn_deg", "Turn it in steps of 15 degrees.");
        return new(kept, wide, @long, at.XCm, at.YCm, (short)Math.Clamp(at.TurnDeg, 0, 359));
    }

    private static string Metres(int cm) => (cm / 100m).ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>Remembers how a bed was, for whoever changed it. Someone Foyer doesn't know yet can't undo.</summary>
    /// <returns>What to undo it by.</returns>
    public static async Task<string> RememberAsync(PotagerDbContext db, BedEntity bed, DateTimeOffset from, BedPlace was, Guid? who, DateTimeOffset now, CancellationToken ct, bool added = false)
    {
        if (who is not { } person) return "";
        var move = new MapMoveEntity { Id = Guid.CreateVersion7(), BedId = bed.Id, MovedBy = person, MovedAt = now, Added = added, Before = was, FromRevision = from, MadeRevision = bed.UpdatedAt };
        db.MapMoves.Add(move);
        await db.SaveChangesAsync(ct);
        var old = now - Undoable;
        await db.MapMoves.Where(m => m.MovedAt < old).ExecuteDeleteAsync(ct);
        await db.MapMoves.Where(m => m.MovedBy == person && !db.MapMoves.Where(o => o.MovedBy == person).OrderByDescending(o => o.MovedAt).ThenByDescending(o => o.Id).Take(Remembered).Select(o => o.Id).Contains(m.Id)).ExecuteDeleteAsync(ct);
        return move.Id.ToString();
    }

    /// <summary>What was changed before this can still be undone: the bed is where that left it.</summary>
    public static Task CarryAsync(PotagerDbContext db, BedEntity bed, DateTimeOffset before, CancellationToken ct) =>
        db.MapMoves.Where(m => m.BedId == bed.Id && m.MadeRevision == before).ExecuteUpdateAsync(s => s.SetProperty(m => m.MadeRevision, bed.UpdatedAt), ct);
}
