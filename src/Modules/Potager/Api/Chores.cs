using Microsoft.EntityFrameworkCore;
using Potager.Contracts.Garden.V1;
using Potager.Data;
using Potager.Rules;

namespace Potager.Api;

/// <param name="About">"Back lawn", with its area when there's more than one. Empty for the whole garden.</param>
/// <param name="Last">The latest record of it, done or skipped.</param>
/// <param name="Done">The latest time it was done.</param>
/// <param name="KeepOff">Said to whoever does it: where it is was sprayed. Empty once that's over.</param>
public sealed record ChoreNow(ChoreEntity Its, string About, string Title, Turns Turns, ChoreDue Due, Offer Offer, ChoreRecordEntity? Last, ChoreRecordEntity? Done, string KeepOff)
{
    public ChoreKind Kind => (ChoreKind)Its.Kind;
    /// <summary>Somebody was to come, on a day that's gone by.</summary>
    public bool DidItHappen(DateOnly today) => Due.Booked && Due.Due < today;
}

/// <param name="Credit">Whom the weather is from, when any of them was offered by it.</param>
public sealed record ChoresNow(IReadOnlyList<ChoreNow> All, string Credit, string CreditUrl);

/// <summary>The home's own chores, each with the day it's offered. Read whole each time: a garden has a dozen.</summary>
public sealed class Chores(PotagerDbContext db, GardenClock clock, IWeather weather, ISettings settings, IFeatures features, INotifier notifier, Sprayings sprayings)
{
    /// <summary>What a chore is, to Foyer: in "Needs a look" and in what people are told of it.</summary>
    public static string AboutOf(Guid chore) => $"chore:{chore}";

    /// <summary>It's been done since people were told.</summary>
    internal Task WithdrawAsync(Guid chore) => notifier.WithdrawAsync(PotagerModule.Id, AboutOf(chore), ct: CancellationToken.None);

    /// <summary>After something's done to it, nobody needs telling. Saved by the SaveChanges that follows.</summary>
    internal void TakeBack(Guid chore) => db.TakeBack(PotagerModule.Id, AboutOf(chore));

    internal ChoreWeather Home => new(settings.Get(GardenSettings.ChoreDry), settings.Get(GardenSettings.ChoreRain), settings.Get(GardenSettings.ChoreWind));

    /// <param name="ct">Stops it.</param>
    /// <param name="only">Just this one.</param>
    public async Task<ChoresNow> NowAsync(CancellationToken ct, Guid? only = null)
    {
        var asked = db.Chores.AsNoTracking().Include(c => c.Ground).Include(c => c.Bed).Include(c => c.Area).Include(c => c.SprayProduct).Where(c => only == null || c.Id == only);
        // There's nowhere to record it, so it isn't asked for.
        if (!features.On(Switches.Spraying)) asked = asked.Where(c => c.Kind != (short)ChoreKind.Spray);
        var all = await asked.OrderBy(c => c.Id).ToListAsync(ct);
        if (all.Count == 0) return new([], "", "");
        Guid?[] ids = [.. all.Select(c => (Guid?)c.Id)];
        // The latest of each, and the latest that wasn't skipped.
        var records = (await db.ChoreRecords.AsNoTracking().Where(r => ids.Contains(r.ChoreId) && !db.ChoreRecords.Any(x => x.ChoreId == r.ChoreId && x.Skipped == r.Skipped && (x.DoneOn > r.DoneOn || (x.DoneOn == r.DoneOn && x.RecordedAt > r.RecordedAt)))).ToListAsync(ct)).ToLookup(r => r.ChoreId);
        var today = clock.Today;
        var home = all.Any(c => c.Wants != 0) ? await weather.GetAsync(today.AddDays(-1), today.AddDays(ForecastDays), ct) : null;
        List<DayForecast> forecast = [.. (home?.Within(HomeWeather.TooOld, clock.Now).Days ?? []).OrderBy(d => d.Day).Select(d => new DayForecast(d.Day, d.RainMm, d.GustKmh))];
        var (areas, labels, off) = (await AreaNames.ReadAsync(db, ct), await LabelsAsync(all, ct), await sprayings.KeepOffAsync(ct));
        List<ChoreNow> now = [.. all.Select(c =>
        {
            var last = records[c.Id].OrderByDescending(r => r.DoneOn).ThenByDescending(r => r.RecordedAt).FirstOrDefault();
            var turns = TurnsOf(c);
            var due = ChoreRules.Due(new(turns, c.StartedOn, last is null ? null : new(last.DoneOn, last.CountsFrom, last.Skipped, last.RecordedAt),
                c is { PutOffTo: { } to, PutOffAt: { } at } ? new(to, at) : null, c is { BookedOn: { } on, BookedAt: { } booked } ? new(on, booked) : null));
            var about = AboutOf(c, areas);
            var kept = (c.GroundId ?? c.BedId) is { } there && off.TryGetValue(there, out var its) ? its.Its : null;
            return new ChoreNow(c, about, ChoreRules.Title((ChoreKind)c.Kind, c.Name, about), turns, due, ChoreRules.Offer(due, (DayWants)c.Wants, forecast, Home, today, labels.TryGetValue(c.Id, out var label) ? label : null, kept?.Free), last, records[c.Id].FirstOrDefault(r => !r.Skipped), kept?.ForWork ?? "");
        }).OrderBy(c => c.Offer.On ?? DateOnly.MaxValue).ThenBy(c => c.Title, StringComparer.CurrentCulture)];
        var by = home is not null && now.Any(c => c.Offer.ByWeather);
        return new(now, by ? home!.Credit : "", by ? home!.CreditUrl : "");
    }

    /// <summary>As far as any forecast goes.</summary>
    private const int ForecastDays = 16;

    public async Task<ChoreNow?> OneAsync(Guid id, CancellationToken ct) => (await NowAsync(ct, id)).All.FirstOrDefault();

    /// <summary>A chore to change, held until it's saved.</summary>
    internal async Task<ChoreEntity> HeldAsync(string said, CancellationToken ct)
    {
        var id = Rpc.Id(said, "Chore");
        var chore = await db.Chores.Where(c => c.Id == id).ForUpdate().FirstOrDefaultAsync(ct) ?? throw Rpc.NotFound("Chore");
        return chore.Kind == (short)ChoreKind.Spray && !features.On(Switches.Spraying) ? throw Rpc.Off(Switches.Spraying) : chore;
    }

    /// <summary>What records that it was done, or skipped. Call it with the chore's row held; null when it's been said already, so pressed twice it's there once.</summary>
    internal async Task<ChoreRecordEntity?> RecordAsync(ChoreEntity chore, DateOnly on, bool skipped, Guid? by, CancellationToken ct)
    {
        if (!skipped && await db.ChoreRecords.AnyAsync(r => r.ChoreId == chore.Id && r.DoneOn == on && !r.Skipped, ct)) return null;
        var now = await OneAsync(chore.Id, ct);
        var record = new ChoreRecordEntity
        {
            Id = Guid.CreateVersion7(), ChoreId = chore.Id, GroundId = chore.GroundId, BedId = chore.BedId, AreaId = chore.AreaId, Kind = chore.Kind, Title = now?.Title ?? chore.Name, DoneOn = on, Skipped = skipped, RecordedBy = by, RecordedAt = Revisions.At(clock.Now),
            CountsFrom = ChoreRules.CountsFrom(TurnsOf(chore), on, now?.Due.Due, skipped), WaterIn = !skipped && chore is { Kind: (short)ChoreKind.Fertilise, WaterIn: true },
        };
        db.ChoreRecords.Add(record);
        return record;
    }

    internal static Turns TurnsOf(ChoreEntity c) => new(OftenOf(c.EveryCount, c.EveryUnit), c.Months, OftenOf(c.OtherCount, c.OtherUnit), c.Once);
    private static Often? OftenOf(short? count, short? unit) => count is { } n && unit is { } u ? new(n, (EveryUnit)u) : null;

    private static string AboutOf(ChoreEntity c, AreaNames areas) =>
        c.Ground is { } ground ? JobRules.In(ground.Name, areas.Of(ground.AreaId)) : c.Bed is { } bed ? JobRules.In(bed.Name, areas.Of(bed)) : c.Area?.Name ?? "";

    /// <summary>The first day each label allows its product there again, by what was sprayed there last.</summary>
    private async Task<Dictionary<Guid, DateOnly>> LabelsAsync(List<ChoreEntity> all, CancellationToken ct)
    {
        Dictionary<Guid, DateOnly> from = [];
        foreach (var c in all.Where(c => c is { Kind: (short)ChoreKind.Spray, SprayProduct.ReapplyDays: not null }))
            if (await db.Sprays.Where(s => s.ProductId == c.SprayProductId && (c.GroundId != null ? s.Grounds.Any(g => g.GroundId == c.GroundId) : s.Beds.Any(b => b.BedId == c.BedId))).MaxAsync(s => (DateTimeOffset?)s.SprayedAt, ct) is { } last)
                from[c.Id] = Withholding.Clear(clock.DayOf(last), c.SprayProduct!.ReapplyDays!.Value);
        return from;
    }
}
