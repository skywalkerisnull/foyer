using Foyer.Host.Data;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Weather;

/// <summary>The weather kept in <c>home</c>: read by every part, and written by whichever container fetched it.</summary>
internal sealed class WeatherStore(HomeDbContext db, IZones zones, TimeProvider clock) : IWeather
{
    public static readonly TimeSpan Every = TimeSpan.FromHours(4);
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
                sun[WeatherRules.DayOf(h.At, zone)] is { } s && h.At >= s.Rises && h.At < s.Sets))],
            [.. days.Select(d => new WeatherDay(d.Day, (double?)d.MinC, (double?)d.MaxC, (double?)d.RainMm, (double?)d.Et0Mm, (double?)d.GustKmh, d.Forecast, sun[d.Day]?.Rises, sun[d.Day]?.Sets))],
            [.. (await UsualAsync(ct)).Select(m => new ClimateMonth(m.Month, (double)m.MeanMinC, (double)m.MeanMaxC, (double)m.MeanRainMm, (double)m.MeanEt0Mm, (double)m.FrostNights))], place.FirstFrost, place.LastFrost);
    }

    /// <summary>Somewhere new takes the old place's weather with it; the same place with another name or climate keeps it.</summary>
    public async Task SetAsync(WeatherPlaceEntity said, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Two adults at once: one, then the other.
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtext('foyer.weather-place'))", ct);
        var now = clock.GetUtcNow();
        said.UpdatedAt = now;
        if (await db.WeatherPlace.FirstOrDefaultAsync(ct) is { } place && (place.LatitudeTenths, place.LongitudeTenths, place.ElevationM) == (said.LatitudeTenths, said.LongitudeTenths, said.ElevationM))
        {
            (place.Town, place.Climate, place.SetBy, place.UpdatedAt) = (said.Town, said.Climate, said.SetBy, now);
        }
        else
        {
            await RemoveAsync(ct);
            db.ChangeTracker.Clear();
            (said.SetAt, said.NextFetchAt) = (now, now);
            db.WeatherPlace.Add(said);
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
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
        var next = now + Every + TimeSpan.FromSeconds(Random.Shared.Next(600));
        return (await db.WeatherPlace.FromSql($"UPDATE home.weather_place SET next_fetch_at = {next}, last_tried_at = {now} WHERE next_fetch_at <= {now} RETURNING *").AsNoTracking().ToListAsync(ct)).SingleOrDefault();
    }

    /// <summary>Tried again sooner than the next ordinary time.</summary>
    public async Task FailedAsync(WeatherPlaceEntity place, CancellationToken ct)
    {
        var again = clock.GetUtcNow() + AfterFailing[Math.Min((int)place.Failures, AfterFailing.Length - 1)];
        await db.WeatherPlace.Where(p => p.SetAt == place.SetAt).ExecuteUpdateAsync(p => p.SetProperty(x => x.NextFetchAt, again).SetProperty(x => x.Failures, x => (short)Math.Min(x.Failures + 1, 1000)), ct);
    }

    /// <summary>Everything from its first hour on is what this answer says, and the days are added up again from it. False when home has moved, or been taken away, since it was asked for: nothing is kept.</summary>
    public async Task<bool> KeepAsync(WeatherPlaceEntity place, IReadOnlyList<WeatherHourEntity> hours, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await StillAsync(place, ct)) return false;
        var (now, zone, begins) = (clock.GetUtcNow(), zones.Home, hours[0].At);
        var longAgo = now.AddDays(-KeepHoursFor);
        await db.WeatherHours.Where(h => h.At >= begins || h.At < longAgo).ExecuteDeleteAsync(ct);
        db.WeatherHours.AddRange(hours);
        var first = WeatherRules.DayOf(begins, zone);
        var midnight = WeatherRules.Begins(first, zone);
        var earlier = await db.WeatherHours.AsNoTracking().Where(h => h.At >= midnight && h.At < begins).ToListAsync(ct);
        await db.WeatherDays.Where(d => d.Day >= first).ExecuteDeleteAsync(ct);
        db.WeatherDays.AddRange(WeatherRules.Days(earlier.Concat(hours), zone).Where(d => d.Day >= first));
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        await db.WeatherPlace.ExecuteUpdateAsync(p => p.SetProperty(x => x.LastOkAt, now).SetProperty(x => x.Failures, (short)0), ct);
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
