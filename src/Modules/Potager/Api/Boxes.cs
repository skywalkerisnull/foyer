using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Potager.Contracts.Garden.V1;
using Potager.Data;
using Potager.Notifications;
using Potager.Rules;

namespace Potager.Api;

/// <param name="Since">When it was last filled, and each time its float was read since, the latest last. Empty: never, that anyone's said.</param>
internal sealed record BoxNow(BedEntity Bed, IReadOnlyList<FillEntity> Since, Level? Level)
{
    /// <summary>What its level is worked out from.</summary>
    public FillEntity? Last => Since.Count > 0 ? Since[^1] : null;
    public FillEntity? Filled => Since.Count > 0 && !Since[0].OnlyLooked ? Since[0] : null;
    /// <summary>When it was last full or fuller: what a reminder is about, so that one more look at it isn't one more reminder.</summary>
    public FillEntity? Began => Since.Count > 0 ? Since[Reservoir.Began([.. Since.Select(Boxes.Reading)])] : null;
}

/// <param name="All">Every wicking box, by its bed.</param>
/// <param name="Watered">With wicking boxes off, the day each was last filled: that was watering it. Empty while they're on.</param>
internal sealed record BoxesNow(IReadOnlyDictionary<Guid, BoxNow> All, HomeWeather? Weather, (double? Yesterday, double? Today) Rained, AreaNames Areas, HomePeople Everyone, IReadOnlyDictionary<Guid, DateOnly> Watered);

/// <summary>What <see cref="Reservoir"/> works from, and the fills it learns from.</summary>
public sealed class Boxes(PotagerDbContext db, GardenClock clock, IWeather weather, INotifier notifier, IPeople people, IFeatures features, ISettings settings)
{
    private static double? Area(BedEntity bed) => bed is not { WidthCm: { } width, LengthCm: { } length } ? null : (bed.Round() ? Math.PI / 4 : 1) * width * length / 10_000;

    internal async Task<BoxesNow> NowAsync(CancellationToken ct, Guid? only = null)
    {
        // Turned off, there are none, and each is watered as any other bed is.
        var beds = !features.On(Switches.Wicking) ? [] : await db.Beds.AsNoTracking().Where(b => b.ReservoirLitres != null && (only == null || b.Id == only)).ToListAsync(ct);
        Guid[] ids = [.. beds.Select(b => b.Id)];
        var since = await SinceAsync(ids, ct);
        var today = clock.Today;
        var first = since.Select(s => clock.DayOf(s.Last().FilledAt)).Append(today.AddDays(-7)).Min();
        var home = await weather.GetAsync(first, today.AddDays(settings.Get(GardenSettings.ForecastDays, Whom.Platform)), ct);
        var crops = await CropsAsync(ids, first, ct);
        var said = await SaidAsync(ids, ct);
        double? Rain(DateOnly day) => home?.Days.FirstOrDefault(d => d.Day == day)?.RainMm;
        BoxNow Now(BedEntity bed) => since[bed.Id].ToList() is { Count: > 0 } its ? new(bed, its, Estimate(bed, crops[bed.Id], said.Contains(bed.Id), home, its[^1], clock.Now)) : new(bed, [], null);
        return new(beds.ToDictionary(b => b.Id, Now), home, (Rain(today.AddDays(-1)), Rain(today)), await AreaNames.ReadAsync(db, ct), await people.AllAsync(ct),
            features.On(Switches.Wicking) ? new Dictionary<Guid, DateOnly>() : (await db.Fills.Where(f => !f.OnlyLooked).GroupBy(f => f.BedId).Select(g => new { g.Key, At = g.Max(f => f.FilledAt) }).ToListAsync(ct)).ToDictionary(f => f.Key, f => clock.DayOf(f.At)));
    }

    /// <summary>While they're off, marks what each was last known to hold, so that the gap teaches nothing when they're on again.</summary>
    internal Task UnwatchAsync(CancellationToken ct) => db.Fills.Where(f => !f.Unwatched && !db.Fills.Any(l => l.BedId == f.BedId && (l.FilledAt > f.FilledAt || (l.FilledAt == f.FilledAt && l.Id > f.Id))))
        .ExecuteUpdateAsync(s => s.SetProperty(f => f.Unwatched, true), ct);

    /// <summary>For each, the last fill and what its float has shown since, the latest last.</summary>
    private async Task<ILookup<Guid, FillEntity>> SinceAsync(Guid[] beds, CancellationToken ct) =>
        (beds.Length == 0 ? [] : await db.Fills.AsNoTracking()
            .Where(f => beds.Contains(f.BedId) && !db.Fills.Any(l => l.BedId == f.BedId && !l.OnlyLooked && (l.FilledAt > f.FilledAt || (l.FilledAt == f.FilledAt && l.Id > f.Id))))
            .OrderBy(f => f.FilledAt).ThenBy(f => f.Id).ToListAsync(ct)).ToLookup(f => f.BedId);

    internal static Reading Reading(FillEntity f) => new(f.FilledAt.UtcDateTime, f.OnlyLooked ? Reservoir.Share((FoundLeft)f.Found) ?? 1 : 1, !f.OnlyLooked);

    private async Task<ILookup<Guid, Crop>> CropsAsync(Guid[] beds, DateOnly since, CancellationToken ct) =>
        (beds.Length == 0 ? [] : await db.Plantings.AsNoTracking().Where(p => p.BedId != null && beds.Contains(p.BedId.Value) && (p.FinishedOn == null || p.FinishedOn >= since)).Select(p => new { p.BedId, p.StartedOn, p.ReadyOn, p.FinishedOn }).ToListAsync(ct))
        .ToLookup(p => p.BedId!.Value, p => new Crop(p.StartedOn, p.ReadyOn, p.FinishedOn));

    /// <summary>Those anything has ever been recorded in.</summary>
    private async Task<HashSet<Guid>> SaidAsync(Guid[] beds, CancellationToken ct) =>
        beds.Length == 0 ? [] : [.. await db.Plantings.Where(p => p.BedId != null && beds.Contains(p.BedId.Value)).Select(p => p.BedId!.Value).Distinct().ToListAsync(ct)];

    /// <summary>Null only when it isn't measured.</summary>
    private Level? Estimate(BedEntity bed, IEnumerable<Crop> crops, bool said, HomeWeather? home, FillEntity since, DateTimeOffset at)
    {
        if (Area(bed) is not { } area) return null;
        DateTime AtHome(DateTimeOffset moment) => TimeZoneInfo.ConvertTime(moment, clock.Zone).DateTime;
        return Reservoir.Estimate(new(area, bed.ReservoirLitres!.Value, (double)bed.WaterFactor, !said), [.. crops], (home?.Days ?? []).Select(d => new WaterDay(d.Day, d.Et0Mm, d.RainMm, d.Forecast ? d.MaxC : null, d.Et0Rough)),
            month => home?.Usual.FirstOrDefault(m => m.Month == month)?.MeanEt0Mm, AtHome(since.FilledAt), AtHome(at), Reading(since).Left, settings.Filling());
    }

    /// <summary>Records that a box was filled, or only what its float shows, and learns from what was found.</summary>
    /// <param name="at">Null for now.</param>
    /// <param name="day">For one only known by its day: done already if it has been filled since.</param>
    internal async Task<FillEntity> FillAsync(Guid bedId, Found found, DateTimeOffset? at, Guid id, Guid? who, CancellationToken ct, DateOnly? day = null, bool onlyLooked = false)
    {
        await using var held = await db.Database.BeginTransactionAsync(ct);
        var bed = await db.Beds.FromSql($"SELECT * FROM potager.beds WHERE id = {bedId} FOR UPDATE").FirstOrDefaultAsync(ct) ?? throw Rpc.NotFound("Bed");
        // Its answer was lost, or it was pressed twice.
        if (await db.Fills.AsNoTracking().FirstOrDefaultAsync(f => f.Id == id, ct) is { } before)
        {
            if (before.BedId != bedId) Problems.Throw("id", "That one's already saved.");
            return before;
        }

        if (bed.ReservoirLitres is null) Problems.Throw("bed_id", "It isn't a wicking box. Say how much water it holds first.");
        if (onlyLooked && !bed.HasFloat) Problems.Throw("only_looked", "It has no float to read. Say so on its page if it has.");
        List<FillEntity> since = [.. (await SinceAsync([bedId], ct))[bedId]];
        var last = since.LastOrDefault();
        if (day is { } on)
        {
            if (since.FirstOrDefault() is { OnlyLooked: false } done && clock.DayOf(done.FilledAt) >= on) return done;
            at = on == clock.Today ? null : GardenClock.At(on, new TimeOnly(12, 0), clock.Zone);
        }

        // A phone's clock may be a little ahead.
        var filled = Revisions.At(at is { } said && said < clock.Now ? said : clock.Now);
        if (at > clock.Now.AddMinutes(10)) Problems.Throw("filled_at", "That hasn't come yet.");
        if (last is not null && filled < last.FilledAt) Problems.Throw("filled_at", last.OnlyLooked ? $"{bed.Name} has been looked at since." : $"{bed.Name} has been filled since.");
        double? expected = null;
        var learned = bed.WaterFactor;
        if (last is not null)
        {
            var from = Reservoir.Began([.. since.Select(Reading)]);
            var began = since[from];
            var home = await weather.GetAsync(clock.DayOf(began.FilledAt), clock.Today, ct);
            var crops = (await CropsAsync([bedId], clock.DayOf(began.FilledAt), ct))[bedId];
            var recorded = (await SaidAsync([bedId], ct)).Contains(bedId);
            expected = Estimate(bed, crops, recorded, home, last, filled)?.Left;
            var level = Estimate(bed, crops, recorded, home, began, filled);
            var share = Reservoir.Share((FoundLeft)found);
            // A float that shows more than it did: somebody filled it since, and what it used can't be told. Nor can it with no weather to go by, or while nobody was asked to fill it.
            if (level is { NoWeather: false } && !since.Skip(from).Any(f => f.Unwatched) && !(last.OnlyLooked && share > Reading(last).Left))
            {
                // More than we thought, with rain about today or nothing said to be in it, needn't mean it uses less.
                var maybe = share > level.Left && (level.RainToday || level.Assumed);
                learned = (decimal)Math.Round(Reservoir.Learn((double)bed.WaterFactor, level.Left, (FoundLeft)found, filled - began.FilledAt, level.RainFilled is not null || maybe, Reading(began).Left), 2);
            }
        }

        var fill = new FillEntity { Id = id, BedId = bedId, FilledAt = filled, Found = (short)found, OnlyLooked = onlyLooked, FactorBefore = bed.WaterFactor, FactorAfter = learned,
            // One that waited on a phone while they were off is only heard of now: the gap goes on after it.
            Unwatched = last is { Unwatched: true } && at < clock.Now, ExpectedLeft = expected is { } left ? (decimal)Math.Round(left, 2) : null, FilledBy = who };
        db.Fills.Add(fill);
        bed.WaterFactor = learned;
        Guid[] earlier = [.. since.Select(f => f.Id)];
        var told = await db.FillNotices.AnyAsync(n => earlier.Contains(n.FillId), ct);
        await db.SaveChangesAsync(ct);
        await held.CommitAsync(ct);
        // The others that want filling are still in "Needs a look".
        if (told && (!onlyLooked || Reservoir.IsPlenty((FoundLeft)found, settings.Filling().Low))) await notifier.WithdrawAsync(PotagerModule.Id, FillNotices.About, ct: CancellationToken.None);
        return fill;
    }

    /// <summary>Removes one, and what the latest taught with it. False when it isn't this person's to remove.</summary>
    internal async Task<bool> RemoveAsync(Guid id, Guid? who, bool anyones, CancellationToken ct)
    {
        await using var held = await db.Database.BeginTransactionAsync(ct);
        var bedId = await db.Fills.Where(f => f.Id == id).Select(f => (Guid?)f.BedId).FirstOrDefaultAsync(ct) ?? throw Rpc.NotFound("Fill");
        var bed = await db.Beds.FromSql($"SELECT * FROM potager.beds WHERE id = {bedId} FOR UPDATE").FirstOrDefaultAsync(ct) ?? throw Rpc.NotFound("Bed");
        var latest = await db.Fills.AsNoTracking().Where(f => f.BedId == bedId).OrderByDescending(f => f.FilledAt).ThenByDescending(f => f.Id).Take(1).ToListAsync(ct);
        var fill = await db.Fills.FirstOrDefaultAsync(f => f.Id == id, ct) ?? throw Rpc.NotFound("Fill");
        if (!May(fill, who, anyones)) return false;
        if (latest[0].Id == id) bed.WaterFactor = fill.FactorBefore;
        // The gap is after the one before it now.
        if (fill.Unwatched) await db.Fills.Where(f => f.BedId == bedId && f.Id != id && (f.FilledAt < fill.FilledAt || (f.FilledAt == fill.FilledAt && f.Id < id))).OrderByDescending(f => f.FilledAt).ThenByDescending(f => f.Id).Take(1)
            .ExecuteUpdateAsync(s => s.SetProperty(f => f.Unwatched, true), ct);
        db.Fills.Remove(fill);
        await db.SaveChangesAsync(ct);
        await held.CommitAsync(ct);
        return true;
    }

    internal static bool May(FillEntity fill, Guid? who, bool anyones) => anyones || (who is not null && fill.FilledBy == who);

    internal Water ToContract(BoxNow box, BoxesNow now)
    {
        var (bed, last, filled, level, today, home) = (box.Bed, box.Last, box.Filled, box.Level, clock.Today, now.Weather);
        var area = Area(bed);
        var water = new Water
        {
            BedId = bed.Id.ToString(), BedName = bed.Name, ReservoirLitres = bed.ReservoirLitres ?? 0, AreaM2 = Math.Round(area ?? 0, 2), Factor = (double)bed.WaterFactor, Known = level is not null, LastFilledAt = filled is null ? "" : Moment(filled.FilledAt), LastFilledBy = now.Everyone.Find(filled?.FilledBy)?.Name ?? "",
            HasFloat = bed.HasFloat, AreaName = now.Areas.Of(bed),
        };
        if (last is { OnlyLooked: true }) (water.LastLookedAt, water.LastShowed) = (Moment(last.FilledAt), (Found)last.Found);
        if (level is null)
        {
            water.Says = area is null ? "Measure it, wide and long, and we can work out when it needs filling." : $"Tell us {(bed.HasFloat ? "what the float shows, or " : "")}when you fill it, and we'll work out when it needs it next.";
            return water;
        }

        (water.FractionLeft, water.About, water.FillBy, water.EmptyOn) = (Math.Round(level.Left, 2), Reservoir.About(level.Left), level.FillBy.Day(), level.EmptyOn.Day());
        water.CountedAsPlanted = level.Assumed;
        (water.Low, water.Empty, water.Says) = (level.Low, level.Empty, string.Join(' ', [.. Reservoir.Says(level, today, bed.HasFloat), .. home is not null && Reservoir.IsCool(today.Month, home.Latitude) ? (string[])["In cool weather it needn't be filled to the top."] : []]));
        if (home is not null) (water.WeatherAsOf, water.WeatherStale, water.Credit, water.CreditUrl) = (home.FetchedAt is { } at ? Moment(at) : "", home.FetchedAt is not { } fetched || clock.Now - fetched >= HomeWeather.Stale, home.Credit, home.CreditUrl);
        return water;
    }

    internal static Fill ToContract(FillEntity f, HomePeople everyone, bool mayDelete)
    {
        var fill = new Fill { Id = f.Id.ToString(), BedId = f.BedId.ToString(), FilledAt = Moment(f.FilledAt), Found = (Found)f.Found, FilledBy = everyone.Find(f.FilledBy)?.Name ?? "", FactorBefore = (double)f.FactorBefore, FactorAfter = (double)f.FactorAfter, MayDelete = mayDelete, OnlyLooked = f.OnlyLooked };
        if (f.ExpectedLeft is { } left) fill.ExpectedLeft = (double)left;
        return fill;
    }

    private static string Moment(DateTimeOffset at) => at.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
}
