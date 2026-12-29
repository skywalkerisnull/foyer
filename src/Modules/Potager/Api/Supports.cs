using Microsoft.EntityFrameworkCore;
using Potager.Contracts.Garden.V1;
using Potager.Data;
using Potager.Rules;

namespace Potager.Api;

/// <summary>What there is to climb, where it is, and what it shades.</summary>
/// <param name="All">Those on a bed with it.</param>
/// <param name="Growing">Everything in the ground, with its plant and bed.</param>
/// <param name="Latitude">Null: nobody has said where home is, and then nothing is said of shade.</param>
/// <param name="TrayWeeks">How long seedlings are in their tray.</param>
internal sealed record SupportsNow(IReadOnlyList<SupportEntity> All, IReadOnlyList<PlantingEntity> Growing, AreaNames Areas, double? Latitude, int TrayWeeks)
{
    /// <summary>How often through a season the sun is looked at.</summary>
    private const int Step = 7;

    private readonly ILookup<Guid?, PlantingEntity> climbing = Growing.Where(p => p.SupportId is not null).ToLookup(p => p.SupportId);

    public IEnumerable<PlantingEntity> On(SupportEntity support) => climbing[support.Id];

    private static bool Solid(SupportEntity s) => s.BlocksSun || s.Kind == (short)SupportKind.Wall;

    /// <summary>The day it's in the ground.</summary>
    public static DateOnly OutOn(PlantingEntity p, int trayWeeks) => p.Start == (short)Start.Tray ? p.StartedOn.AddDays(7 * trayWeeks) : p.StartedOn;

    private int Height(SupportEntity s, DateOnly? on) => Shade.Height(s.HeightCm, Solid(s), On(s).Select(p => (int)(p.Plant.HeightCm ?? s.HeightCm) is var full && on is { } day ? Shade.Grown(full, OutOn(p, TrayWeeks), p.ReadyOn, day) : full));

    /// <param name="day">Whose sun.</param>
    /// <param name="grown">The day whose growth, or null for all there'll be of it.</param>
    public Shadow? ShadowOf(SupportEntity support, DateOnly day, DateOnly? grown) =>
        Latitude is { } latitude && SupportText.Ends(support) is not null && Areas.All.FirstOrDefault(a => a.Id == SupportText.AreaOf(support)) is { } area && Height(support, grown) is > 0 and var height
            && Shade.Of(height, latitude, day, area.NorthDeg) is { Length: >= 1 } shadow ? shadow : null;

    /// <summary>What to say of shade to one that's growing: what may shade it before it's ready, and what it may shade where it climbs.</summary>
    public IEnumerable<string> Says(PlantingEntity planting, DateOnly today)
    {
        if (Latitude is null) yield break;
        foreach (var by in All.Where(s => s.Id != planting.SupportId && Shades(s, planting, today))) yield return $"{SupportText.The(by, Areas, start: true)} may shade it at midday.";
        if (All.FirstOrDefault(s => s.Id == planting.SupportId) is not { } its) yield break;
        // The wall was there before it.
        if (Solid(its)) yield break;
        List<string> under = [.. Growing.Where(p => p.SupportId != its.Id && Shades(its, p, today)).Select(p => JobRules.Name(p.Plant.Name)).Distinct()];
        if (under.Count > 0) yield return $"Up there it may shade the {JobRules.List(under)} at midday.";
    }

    private bool Shades(SupportEntity support, PlantingEntity planting, DateOnly today)
    {
        if (Middle(planting) is not { } at || planting.Bed!.AreaId != SupportText.AreaOf(support) || SupportText.Ends(support) is not { } line) return false;
        var from = planting.StartedOn > today ? planting.StartedOn : today;
        var to = planting.ReadyOn is { } ready && ready > from ? ready : from;
        for (var day = from; day < to; day = day.AddDays(Step)) if (Holds(day)) return true;
        return Holds(to);
        bool Holds(DateOnly day) => ShadowOf(support, day, day) is { } shadow && Shade.Holds(line, shadow, at.X, at.Y);
    }

    /// <summary>The middle of its place, on the map. Null when that isn't known.</summary>
    private static (double X, double Y)? Middle(PlantingEntity p)
    {
        if (p.Bed is not { WidthCm: { } width, LengthCm: { } length, XCm: { } x, YCm: { } y, TurnDeg: { } turn } bed) return null;
        if (bed.Round()) return (x, y);
        if (p.Plot is not { } plot) return null;
        var (sin, cos) = Math.SinCos(turn * Math.PI / 180);
        double across = plot.X + (plot.Width - width) / 2.0, down = plot.Y + (plot.Length - length) / 2.0;
        return (x + across * cos - down * sin, y + across * sin + down * cos);
    }
}

/// <summary>What a support is called, and its two ends.</summary>
internal static class SupportText
{
    public static Line? Ends(SupportEntity s) => s switch
    {
        { Bed: { WidthCm: { } width, LengthCm: { } length, XCm: { } x, YCm: { } y, TurnDeg: { } turn } bed, Side: { } side } => SupportPlaces.On(new(x, y, width, length, turn), bed.Round(), (Side)side),
        { X1Cm: { } x1, Y1Cm: { } y1, X2Cm: { } x2, Y2Cm: { } y2 } => new(x1, y1, x2, y2),
        _ => null,
    };

    public static Guid? AreaOf(SupportEntity s) => s.BedId is null ? s.AreaId : s.Bed?.AreaId;

    /// <summary>Which edge, by the compass. Unspecified for one whose bed isn't on the map.</summary>
    public static Edge Along(SupportEntity s, AreaNames areas) =>
        s is not { Bed: { } bed, Side: { } side } ? Edge.Unspecified : bed.Round() || (Side)side == Side.Middle ? Edge.Middle : areas.Up(bed) is { } up ? (Edge)(1 + SupportPlaces.Faces((Side)side, up)) : Edge.Unspecified;

    /// <summary>"Trellis on the north edge of Back fence", or the name it's been given.</summary>
    public static string Called(SupportEntity s, AreaNames areas)
    {
        if (s.Name.Length > 0) return s.Name;
        var kind = ((SupportKind)s.Kind).ToString();
        if (s.Bed is not { } bed) return areas.All.Count > 1 && areas.All.FirstOrDefault(a => a.Id == s.AreaId) is { } area ? $"{kind} in {area.Name}" : kind;
        return Along(s, areas) switch { Edge.Unspecified => $"{kind} on {bed.Name}", Edge.Middle => $"{kind} in the middle of {bed.Name}", var edge => $"{kind} on the {edge.ToString().ToLowerInvariant()} edge of {bed.Name}" };
    }

    /// <summary>In a sentence. A name stands by itself.</summary>
    public static string The(SupportEntity s, AreaNames areas, bool start)
    {
        var called = Called(s, areas);
        return s.Name.Length > 0 ? called : (start ? "The " : "the ") + char.ToLowerInvariant(called[0]) + called[1..];
    }
}

public sealed class Supports(PotagerDbContext db, GardenClock clock, IWeather weather, ISettings settings)
{
    internal DateOnly Today => clock.Today;

    /// <param name="on">A day before today, for what was in the ground then.</param>
    /// <param name="home">The weather, when it's been read already.</param>
    internal async Task<SupportsNow> NowAsync(CancellationToken ct, DateOnly? on = null, HomeWeather? home = null)
    {
        var plantings = db.Plantings.AsNoTracking().Include(p => p.Plant).Include(p => p.Bed).Where(p => p.BedId != null);
        var all = await db.Supports.AsNoTracking().Include(s => s.Bed).OrderBy(s => s.AddedAt).ThenBy(s => s.Id).ToListAsync(ct);
        // Most gardens have none, and then nothing else is needed.
        if (all.Count == 0) return new([], [], await AreaNames.ReadAsync(db, ct), null, TrayWeeks);
        var growing = await (on is { } day ? plantings.InOn(day) : plantings.Where(p => p.FinishedOn == null)).OrderBy(p => p.StartedOn).ThenBy(p => p.Id).ToListAsync(ct);
        home ??= await weather.GetAsync(clock.Today, clock.Today, ct);
        return new([.. all.OrderBy(s => s.Bed?.NameKey ?? "~", StringComparer.Ordinal)], growing, await AreaNames.ReadAsync(db, ct), home?.Latitude, TrayWeeks);
    }

    private int TrayWeeks => settings.Get(GardenSettings.TrayWeeks);

    /// <summary>It climbs, it isn't still a seedling in a tray, and it has nothing to climb.</summary>
    internal bool Needs(PlantingEntity p) => p is { FinishedOn: null, SupportId: null, BeforeSupports: false, Plant.Climbs: true } && SupportsNow.OutOn(p, TrayWeeks) <= clock.Today;

    /// <summary>What was asked for, or the home's choice.</summary>
    internal ShadeDay Which(ShadeDay asked) => asked != ShadeDay.Unspecified ? asked : settings.Get(GardenSettings.ShadeDay) switch { GardenSettings.Midwinter => ShadeDay.Midwinter, GardenSettings.Off => ShadeDay.Off, _ => ShadeDay.Today };

    /// <summary>What to say when it'll blow and something's up a support. Empty otherwise.</summary>
    internal async Task<string> WindAsync(CancellationToken ct)
    {
        if (!await db.Plantings.AnyAsync(p => p.FinishedOn == null && p.SupportId != null, ct)) return "";
        var ahead = settings.Get(GardenSettings.WindAhead);
        return StrongWind.Says(await weather.GetAsync(clock.Today, clock.Today.AddDays(ahead / 24 + 1), ct), clock.Now, clock.Zone, settings.Get(GardenSettings.WindKmh), ahead);
    }
}
