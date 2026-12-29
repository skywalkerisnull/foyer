using Foyer.Host.Data;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Weather;

/// <summary>The weather kept in <c>home</c>: read by every part, and written by whichever container fetched it.</summary>
internal sealed class WeatherStore(HomeDbContext db, IZones zones, TimeProvider clock) : IWeather
{
    /// <summary>Home Assistant is in the house, and what its sensors say is of use by the hour.</summary>
    private static readonly TimeSpan Every = TimeSpan.FromHours(4), EveryInTheHouse = TimeSpan.FromHours(1);
    private static readonly TimeSpan[] AfterFailing = [TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(30), TimeSpan.FromHours(1)];
    private const int KeepHoursFor = 40, YearsPast = 10;

    public DateOnly Today => WeatherRules.DayOf(clock.GetUtcNow(), zones.Home);

    public Task<WeatherPlaceEntity?> PlaceAsync(CancellationToken ct) => db.WeatherPlace.AsNoTracking().FirstOrDefaultAsync(ct);
    public Task<List<ClimateMonthEntity>> UsualAsync(CancellationToken ct) => db.ClimateMonths.AsNoTracking().OrderBy(m => m.Month).ToListAsync(ct);

    public async Task<HomeWeather?> GetAsync(DateOnly first, DateOnly last, CancellationToken ct = default)
    {
        if (await PlaceAsync(ct) is not { } place) return null;
        var (latitude, longitude, zone) = (place.LatitudeTenths / 10.0, place.LongitudeTenths / 10.0, zones.Home);
        var (from, to) = (WeatherRules.Begins(first, zone), WeatherRules.Begins(last.AddDays(1), zone));
        var hours = await db.WeatherHours.AsNoTracking().Where(h => h.At >= from && h.At < to).OrderBy(h => h.At).ToListAsync(ct);
        var days = await db.WeatherDays.AsNoTracking().Where(d => d.Day >= first && d.Day <= last && d.Hours >= WeatherRules.WholeDay).OrderBy(d => d.Day).ToListAsync(ct);
        var sun = Enumerable.Range(0, Math.Max(0, last.DayNumber - first.DayNumber + 1)).Select(first.AddDays).ToDictionary(d => d, d => Sun.On(d, latitude, longitude));
        return new(place.Town, (Climate)(place.Climate != 0 ? place.Climate : place.SuggestedClimate), latitude, longitude, place.LastOkAt,
            [.. hours.Select(h => new WeatherHour(h.At, (double?)h.TemperatureC, h.HumidityPct, (double?)h.DewPointC, (double?)h.RainMm, h.RainChancePct, (double?)h.WindKmh, (double?)h.GustKmh, h.WindFromDeg, h.CloudPct, (double?)h.Et0Mm, (double?)h.SoilC, h.Forecast,
                sun[WeatherRules.DayOf(h.At, zone)] is { } s && h.At >= s.Rises && h.At < s.Sets) { ForecastWindKmh = (double?)h.ForecastWindKmh })],
            [.. days.Select(d => new WeatherDay(d.Day, (double?)d.MinC, (double?)d.MaxC, (double?)d.RainMm, (double?)d.Et0Mm, (double?)d.GustKmh, d.Forecast, sun[d.Day]?.Rises, sun[d.Day]?.Sets, d.Et0Rough))],
            [.. (await UsualAsync(ct)).Select(m => new ClimateMonth(m.Month, (double)m.MeanMinC, (double)m.MeanMaxC, (double)m.MeanRainMm, (double)m.MeanEt0Mm, (double)m.FrostNights))], place.UsualFirstFrost, place.UsualLastFrost, WeatherRules.Credit(place), place.AsksOpenMeteo ? OpenMeteo.Address : "", place.Trouble)
        { HoursAt = place.HoursAt };
    }

    /// <summary>What the forecast in use doesn't give, in words. By the hours to come: a sensor's past isn't a forecast.</summary>
    public async Task<IReadOnlyList<string>> MissingAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var has = await db.WeatherHours.Where(h => h.At > now && h.TemperatureC != null).GroupBy(_ => 1).Select(all => new
        {
            Rain = all.Any(h => h.RainMm != null), Chance = all.Any(h => h.RainChancePct != null), Wind = all.Any(h => h.WindKmh != null), Gust = all.Any(h => h.GustKmh != null), Humidity = all.Any(h => h.HumidityPct != null),
        }).FirstOrDefaultAsync(ct);
        if (has is null) return ["hours, only days"];
        return [.. new[] { (has.Rain, "rain"), (has.Chance, "the chance of rain"), (has.Wind, "wind"), (has.Gust, "gusts"), (has.Humidity, "humidity") }.Where(f => !f.Item1).Select(f => f.Item2)];
    }

    /// <summary>Somewhere new takes the old place's weather with it; the same place with another name or climate keeps it. Where the weather comes from stays as it was; <paramref name="source"/> is for the first place.</summary>
    public async Task SetAsync(WeatherPlaceEntity said, short source, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Two adults at once: one, then the other.
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtext('foyer.weather-place'))", ct);
        var now = clock.GetUtcNow();
        said.UpdatedAt = now;
        var had = await db.WeatherPlace.FirstOrDefaultAsync(ct);
        if (had is { } place && (place.LatitudeTenths, place.LongitudeTenths, place.ElevationM) == (said.LatitudeTenths, said.LongitudeTenths, said.ElevationM))
        {
            (place.Town, place.Climate, place.OwnFirstFrost, place.OwnLastFrost, place.SetBy, place.UpdatedAt) = (said.Town, said.Climate, said.OwnFirstFrost, said.OwnLastFrost, said.SetBy, now);
        }
        else
        {
            await RemoveAsync(ct);
            db.ChangeTracker.Clear();
            (said.SetAt, said.NextFetchAt, said.Source) = (now, now, source);
            if (had is not null) Come(said, had);
            db.WeatherPlace.Add(said);
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>Another source's weather isn't this one's: what there was goes, and whatever is being fetched isn't kept.</summary>
    public async Task<bool> SetSourceAsync(WeatherPlaceEntity from, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtext('foyer.weather-place'))", ct);
        if ((await db.WeatherPlace.FromSql($"SELECT * FROM home.weather_place FOR UPDATE").ToListAsync(ct)).SingleOrDefault() is not { } place) return false;
        var now = clock.GetUtcNow();
        if ((place.Source, place.HouseWeather, place.FillIn) != (from.Source, from.HouseWeather, from.FillIn))
        {
            await db.WeatherHours.ExecuteDeleteAsync(ct);
            await db.WeatherDays.ExecuteDeleteAsync(ct);
            (place.LastOkAt, place.HoursAt, place.HouseCredit) = (null, null, null);
        }

        Come(place, from);
        (place.SetAt, place.NextFetchAt, place.Failures, place.Trouble, place.UpdatedAt) = (now, now, 0, "", now);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    private static void Come(WeatherPlaceEntity to, WeatherPlaceEntity from)
    {
        (to.Source, to.HouseWeather, to.FillIn) = (from.Source, from.HouseWeather, from.FillIn);
        (to.RainSensor, to.WindSensor, to.GustSensor, to.TemperatureSensor, to.HumiditySensor) = (from.RainSensor, from.WindSensor, from.GustSensor, from.TemperatureSensor, from.HumiditySensor);
    }

    public async Task ClearAsync(CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await RemoveAsync(ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>The place first: whoever is keeping weather for it has it locked, and finishes before the rest goes.</summary>
    private async Task RemoveAsync(CancellationToken ct)
    {
        await db.WeatherPlace.ExecuteDeleteAsync(ct);
        await db.WeatherHours.ExecuteDeleteAsync(ct);
        await db.WeatherDays.ExecuteDeleteAsync(ct);
        await db.ClimateMonths.ExecuteDeleteAsync(ct);
    }

    /// <summary>The place, for whichever container asks first once it's due; null for the others, and when there's nothing to do. One that stops half way is made up for at the next ordinary time.</summary>
    public async Task<WeatherPlaceEntity?> ClaimAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        // Not on the hour with everyone else.
        var aside = TimeSpan.FromSeconds(Random.Shared.Next(600));
        var (next, soon) = (now + Every + aside, now + EveryInTheHouse + aside);
        return (await db.WeatherPlace.FromSql($"UPDATE home.weather_place SET next_fetch_at = CASE WHEN source = {WeatherPlaceEntity.HomeAssistant} THEN {soon} ELSE {next} END, last_tried_at = {now} WHERE next_fetch_at <= {now} AND source <> {WeatherPlaceEntity.NotChosen} RETURNING *").AsNoTracking().ToListAsync(ct)).SingleOrDefault();
    }

    /// <summary>Tried again sooner than the next ordinary time, unless it was told to ask less.</summary>
    public async Task FailedAsync(WeatherPlaceEntity place, string why, bool soon, CancellationToken ct)
    {
        var trouble = why[..Math.Min(why.Length, 300)];
        var its = db.WeatherPlace.Where(p => p.SetAt == place.SetAt);
        await its.ExecuteUpdateAsync(p => p.SetProperty(x => x.Trouble, trouble), ct);
        if (!soon) return;
        var again = clock.GetUtcNow() + AfterFailing[Math.Min((int)place.Failures, AfterFailing.Length - 1)];
        await its.ExecuteUpdateAsync(p => p.SetProperty(x => x.NextFetchAt, again).SetProperty(x => x.Failures, x => (short)Math.Min(x.Failures + 1, 1000)), ct);
    }

    /// <summary>Everything from its first hour on is what this answer says, and the days are added up again from it. False when home has moved, or been taken away, since it was asked for: nothing is kept.</summary>
    public async Task<bool> KeepAsync(WeatherPlaceEntity place, Fetched fetched, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await StillAsync(place, ct)) return false;
        var (now, zone, hours) = (clock.GetUtcNow(), zones.Home, fetched.Hours);
        // With days alone, nothing before today's midnight is touched.
        var begins = hours.Count > 0 ? hours[0].At : WeatherRules.Begins(Today, zone);
        // What was last expected of an hour that's gone stands in for what nobody measured, and of those ahead when they couldn't be had this time.
        List<WeatherHourEntity> last = place.Source == WeatherPlaceEntity.HomeAssistant ? await db.WeatherHours.AsNoTracking().Where(h => h.At >= begins && (fetched.HoursFailed || h.At <= now)).ToListAsync(ct) : [];
        hours = HouseRules.Merge(hours, last);
        // They're as old as they were.
        var hoursKept = last.Any(h => h.At > now);
        var longAgo = now.AddDays(-KeepHoursFor);
        await db.WeatherHours.Where(h => h.At >= begins || h.At < longAgo).ExecuteDeleteAsync(ct);
        db.WeatherHours.AddRange(hours);
        var first = WeatherRules.DayOf(begins, zone);
        var midnight = WeatherRules.Begins(first, zone);
        var earlier = await db.WeatherHours.AsNoTracking().Where(h => h.At >= midnight && h.At < begins).ToListAsync(ct);
        var had = await db.WeatherDays.AsNoTracking().Where(d => d.Day >= first && d.Day <= Today).ToListAsync(ct);
        var given = fetched.DaysFailed ? await db.WeatherDays.AsNoTracking().Where(d => d.Day >= Today && d.Hours >= WeatherRules.WholeDay).ToListAsync(ct) : fetched.Days;
        await db.WeatherDays.Where(d => d.Day >= first).ExecuteDeleteAsync(ct);
        var added = WeatherRules.Days(earlier.Concat(hours), zone).Where(d => d.Day >= first).ToList();
        var daysKept = fetched.DaysFailed && given.Any(g => !added.Any(d => d.Day == g.Day && d.Hours >= WeatherRules.WholeDay));
        db.WeatherDays.AddRange(WeatherRules.Complete(added, [.. given.Where(d => d.Day >= first)], had, place.LatitudeTenths / 10.0, hoursKept ? Today : null));
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        DateTimeOffset? hoursAt = hours.Any(h => h.At > now) ? now : null;
        await db.WeatherPlace.ExecuteUpdateAsync(p => p.SetProperty(x => x.LastOkAt, x => daysKept ? x.LastOkAt : now).SetProperty(x => x.HoursAt, x => hoursKept ? x.HoursAt : hoursAt).SetProperty(x => x.Failures, (short)0).SetProperty(x => x.Trouble, fetched.Trouble).SetProperty(x => x.HouseCredit, fetched.Credit), ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    /// <summary>The ten whole years to work out the usual weather from; null when it's been done. A year is added in July, when there's no doubt it's all there.</summary>
    public (DateOnly From, DateOnly To)? YearsWanted(WeatherPlaceEntity place)
    {
        var last = new DateOnly(Today.Year - 1, 12, 31);
        return place.ClimateTo is { } had && (had >= last || Today.Month < 7) ? null : (new(last.Year - YearsPast + 1, 1, 1), last);
    }

    public async Task KeepUsualAsync(WeatherPlaceEntity place, UsualWeather usual, (DateOnly From, DateOnly To) years, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await StillAsync(place, ct)) return;
        await db.ClimateMonths.ExecuteDeleteAsync(ct);
        db.ClimateMonths.AddRange(usual.Months);
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        var looks = (short)ClimateRules.Suggest(usual.Months).Climate;
        await db.WeatherPlace.ExecuteUpdateAsync(p => p.SetProperty(x => x.SuggestedClimate, looks).SetProperty(x => x.FirstFrost, usual.FirstFrost).SetProperty(x => x.LastFrost, usual.LastFrost)
            .SetProperty(x => x.ClimateFrom, years.From).SetProperty(x => x.ClimateTo, years.To), ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>Whether home is still where it was when this was asked for, held until it's kept.</summary>
    private async Task<bool> StillAsync(WeatherPlaceEntity place, CancellationToken ct) =>
        (await db.WeatherPlace.FromSql($"SELECT * FROM home.weather_place WHERE set_at = {place.SetAt} FOR UPDATE").AsNoTracking().ToListAsync(ct)).Count > 0;
}
