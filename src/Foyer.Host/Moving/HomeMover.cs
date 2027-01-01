using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Infrastructure;
using Foyer.Host.Weather;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Moving;

/// <summary>A move, with the two homes it's between.</summary>
internal sealed record MoveThere(MoveEntity Move, HomeEntity From, HomeEntity To);

/// <summary>Where they're moving to, as it was said.</summary>
internal sealed record Destination(string Town, short LatitudeTenths, short LongitudeTenths, short? ElevationM, string Zone);

/// <summary>
/// Keeps the homes and the moves between them, and changes home over (ADR-0027). Where home is stays in <c>weather_place</c>, which everything that asks for the weather reads. A move writes that
/// down with the home they leave, puts the new one there, and starts its weather from that moment; taking it back does the same the other way.
/// </summary>
internal sealed class HomeMover(HomeDbContext db, IZones zones, ISettings settings, TimeProvider clock)
{
    /// <summary>The move that's coming, else the last one made.</summary>
    public async Task<MoveThere?> CurrentAsync(CancellationToken ct) => await db.Moves.AsNoTracking().OrderBy(m => m.SwitchedAt != null).ThenByDescending(m => m.SwitchedAt).FirstOrDefaultAsync(ct) is { } move ? await WithAsync(move, ct) : null;

    /// <summary>Every move there is, the first made first and the one to come last, as the parts know them.</summary>
    public async Task<IReadOnlyList<HomeMove>> AllAsync(CancellationToken ct)
    {
        var moves = await db.Moves.AsNoTracking().OrderBy(m => m.SwitchedAt == null).ThenBy(m => m.SwitchedAt).ToListAsync(ct);
        if (moves.Count == 0) return [];
        var homes = await db.Homes.AsNoTracking().ToDictionaryAsync(h => h.Id, ct);
        // Where they are now is as it is now: its climate may have been learned or put right since.
        foreach (var home in homes.Values.Where(h => h.UntilAt is null && (h.FromAt is not null || moves.Exists(m => m.FromHome == h.Id)))) await AsItIsAsync(home, ct);
        return [.. moves.Select(m => (Move: m, From: homes[m.FromHome], To: homes[m.ToHome])).Select(m => new HomeMove(m.Move.Id, m.From.Name, m.To.Name, m.Move.SwitchedAt, MoveRules.ClimateOf(m.From), MoveRules.ClimateOf(m.To), m.To.LatitudeTenths > 0))];
    }

    /// <summary>The move they left a home at.</summary>
    public Task<Guid?> LeftAtAsync(Guid home, CancellationToken ct) => db.Moves.Where(m => m.FromHome == home && m.SwitchedAt != null).Select(m => (Guid?)m.Id).FirstOrDefaultAsync(ct);

    private async Task<MoveThere> WithAsync(MoveEntity move, CancellationToken ct)
    {
        var two = await db.Homes.AsNoTracking().Where(h => h.Id == move.FromHome || h.Id == move.ToHome).ToDictionaryAsync(h => h.Id, ct);
        return new(move, two[move.FromHome], two[move.ToHome]);
    }

    /// <summary>The home they're in now, as it is now: what was written of it with what's so today.</summary>
    public async Task<HomeEntity> AsItIsAsync(HomeEntity home, CancellationToken ct)
    {
        if (await db.WeatherPlace.AsNoTracking().FirstOrDefaultAsync(ct) is { } place) place.CopyTo(home);
        else Nowhere().CopyTo(home);
        home.Zone = zones.Home.Id;
        return home;
    }

    /// <summary>The last day a move can be taken back; null when that's over, or there's been another since.</summary>
    public DateOnly? TakeBackUntil(MoveThere there) => there.Move.SwitchedAt is { } at && there.To.UntilAt is null && MoveRules.TakeBackUntil(at, settings.Get(HomeSettings.TakeBackMove), zones.Home) is var last && Today <= last ? last : null;

    public DateOnly Today => WeatherRules.DayOf(clock.GetUtcNow(), zones.Home);

    public async Task PlanAsync(Destination to, string? name, string? nowName, DateOnly day, Guid by, CancellationToken ct)
    {
        await using var turn = await BeginAsync(ct);
        var now = clock.GetUtcNow();
        var place = await db.WeatherPlace.AsNoTracking().FirstOrDefaultAsync(ct);
        var move = await db.Moves.SingleOrDefaultAsync(m => m.SwitchedAt == null, ct);
        HomeEntity from, had;
        if (move is null)
        {
            // The one they moved to last, or the first there is to write down.
            from = await db.Homes.FirstOrDefaultAsync(h => h.UntilAt == null, ct) ?? db.Homes.Add(new() { Id = Guid.CreateVersion7(), Name = MoveRules.ShortName(place?.Town ?? ""), Town = "", Zone = zones.Home.Id }).Entity;
            had = Add();
            db.Moves.Add(move = new() { Id = Guid.CreateVersion7(), FromHome = from.Id, ToHome = had.Id });
        }
        else
        {
            from = await db.Homes.SingleAsync(h => h.Id == move.FromHome, ct);
            had = await db.Homes.SingleAsync(h => h.Id == move.ToHome, ct);
            if ((had.LatitudeTenths, had.LongitudeTenths, had.ElevationM, had.Town) != (to.LatitudeTenths, to.LongitudeTenths, to.ElevationM, to.Town))
            {
                // Another place is another home: whoever is looking at what the last one would change can't change over to this one by it.
                var old = had;
                had = Add();
                move.ToHome = had.Id;
                db.Homes.Remove(old);
            }
        }

        if (nowName is not null) from.Name = nowName;
        had.Name = name ?? MoveRules.ShortName(to.Town);
        had.Zone = to.Zone;
        // What it's usually like there is asked of Open-Meteo only by a home that asks it already.
        if (had.ClimateTo is null) had.LookAt = place?.AsksOpenMeteo == true ? now : null;
        (move.Day, move.PlannedBy, move.PlannedAt) = (day, by, now);
        await db.SaveChangesAsync(ct);
        await turn.CommitAsync(ct);

        HomeEntity Add() => db.Homes.Add(new()
        {
            Id = Guid.CreateVersion7(), Name = "", Town = to.Town, LatitudeTenths = to.LatitudeTenths, LongitudeTenths = to.LongitudeTenths, ElevationM = to.ElevationM, Zone = to.Zone,
        }).Entity;
    }

    public async Task CancelAsync(CancellationToken ct)
    {
        await using var turn = await BeginAsync(ct);
        if (await db.Moves.SingleOrDefaultAsync(m => m.SwitchedAt == null, ct) is not { } move) return;
        db.Moves.Remove(move);
        await db.SaveChangesAsync(ct);
        await db.Homes.Where(h => h.Id == move.ToHome).ExecuteDeleteAsync(ct);
        // The home they're in is written down for a move. With none, it's only where home is.
        await db.Homes.Where(h => h.Id == move.FromHome && h.FromAt == null && !db.Moves.Any(m => m.FromHome == h.Id || m.ToHome == h.Id)).ExecuteDeleteAsync(ct);
        await turn.CommitAsync(ct);
    }

    /// <summary>Changes home over, as of now. False when it isn't what they were shown: another adult has changed it, or done it.</summary>
    public async Task<bool> SwitchAsync(Guid id, Guid shown, Guid by, CancellationToken ct)
    {
        await using var turn = await BeginAsync(ct);
        if (await db.Moves.SingleOrDefaultAsync(m => m.Id == id && m.ToHome == shown && m.SwitchedAt == null, ct) is not { } move) return false;
        var now = clock.GetUtcNow();
        var (from, to) = (await db.Homes.SingleAsync(h => h.Id == move.FromHome, ct), await db.Homes.SingleAsync(h => h.Id == move.ToHome, ct));
        await HoldPlaceAsync(ct);
        if (MoveRules.Refuses(to.Name, Zones.Find(to.Zone) ?? TimeZoneInfo.Utc, zones.Home, now) is { } no) throw RpcErrors.FailedPrecondition(no);
        await AsItIsAsync(from, ct);
        await KeepMonthsAsync(from, ct);
        (from.UntilAt, to.FromAt, to.LookAt) = (now, now, null);
        // Only a home that asked Open-Meteo goes on asking. Home Assistant's own are for the other house until someone says otherwise.
        to.Source = from.Source == PlaceFacts.OpenMeteo ? PlaceFacts.OpenMeteo : PlaceFacts.NotChosen;
        (move.SwitchedAt, move.SwitchedBy, move.TakenBackAt, move.TakenBackBy) = (now, by, null, null);
        await db.SaveChangesAsync(ct);
        // What was still to come was the other place's. What has been stays: it's the weather where home was.
        var today = WeatherRules.DayOf(now, zones.Home);
        await db.WeatherHours.Where(h => h.At > now).ExecuteDeleteAsync(ct);
        await db.WeatherDays.Where(d => d.Day > today).ExecuteDeleteAsync(ct);
        await GoToAsync(to, by, now, ct);
        await turn.CommitAsync(ct);
        return true;
    }

    /// <summary>As if they hadn't moved yet: it's a move to come again. False when there's none to take back.</summary>
    public async Task<bool> TakeBackAsync(Guid id, Guid by, CancellationToken ct)
    {
        await using var turn = await BeginAsync(ct);
        if (await db.Moves.SingleOrDefaultAsync(m => m.Id == id && m.SwitchedAt != null, ct) is not { } move || TakeBackUntil(await WithAsync(move, ct)) is null) return false;
        var (now, since) = (clock.GetUtcNow(), move.SwitchedAt!.Value);
        var (from, to) = (await db.Homes.SingleAsync(h => h.Id == move.FromHome, ct), await db.Homes.SingleAsync(h => h.Id == move.ToHome, ct));
        // Another has been planned since: it goes, as there's one move to come at a time.
        if (await db.Moves.SingleOrDefaultAsync(m => m.SwitchedAt == null, ct) is { } next)
        {
            db.Moves.Remove(next);
            db.Homes.Remove(await db.Homes.SingleAsync(h => h.Id == next.ToHome, ct));
        }

        await HoldPlaceAsync(ct);
        // What was learned or put right of the new place is kept with it, for when they do move.
        await AsItIsAsync(to, ct);
        await KeepMonthsAsync(to, ct);
        (from.UntilAt, to.FromAt) = (null, null);
        (move.SwitchedAt, move.SwitchedBy, move.TakenBackAt, move.TakenBackBy) = (null, null, now, by);
        await db.SaveChangesAsync(ct);
        var day = WeatherRules.DayOf(since, zones.Home);
        await db.WeatherHours.Where(h => h.At > since).ExecuteDeleteAsync(ct);
        await db.WeatherDays.Where(d => d.Day > day).ExecuteDeleteAsync(ct);
        await GoToAsync(from, by, now, ct);
        await turn.CommitAsync(ct);
        return true;
    }

    /// <summary>A home they're moving to whose climate is still to be asked about, for whichever container asks first.</summary>
    public async Task<HomeEntity?> ClaimLookAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        if (await db.Homes.AsNoTracking().Where(h => h.LookAt <= now).Select(h => (Guid?)h.Id).FirstOrDefaultAsync(ct) is not { } id) return null;
        // One that doesn't answer is asked again in an hour.
        var again = now.AddHours(1);
        return await db.Homes.Where(h => h.Id == id && h.LookAt <= now).ExecuteUpdateAsync(h => h.SetProperty(x => x.LookAt, again), ct) == 0 ? null : await db.Homes.AsNoTracking().SingleOrDefaultAsync(h => h.Id == id, ct);
    }

    public async Task KeepLookAsync(HomeEntity home, UsualWeather usual, (DateOnly From, DateOnly To) years, CancellationToken ct)
    {
        await using var turn = await BeginAsync(ct);
        // Changed over, or not moving there, while it was being asked.
        if (await db.Homes.SingleOrDefaultAsync(h => h.Id == home.Id && h.LookAt != null, ct) is not { } row) return;
        (row.SuggestedClimate, row.FirstFrost, row.LastFrost, row.ClimateFrom, row.ClimateTo, row.LookAt) = ((short)ClimateRules.Suggest(usual.Months).Climate, usual.FirstFrost, usual.LastFrost, years.From, years.To, null);
        await PutMonthsAsync(row.Id, usual.Months, ct);
        await turn.CommitAsync(ct);
    }

    private async Task GoToAsync(HomeEntity to, Guid by, DateTimeOffset now, CancellationToken ct)
    {
        await db.WeatherPlace.ExecuteDeleteAsync(ct);
        await db.ClimateMonths.ExecuteDeleteAsync(ct);
        if (to.HasPlace)
        {
            var place = new WeatherPlaceEntity { Town = to.Town, SetBy = by, SetAt = now, NextFetchAt = now, UpdatedAt = now };
            to.CopyTo(place);
            db.WeatherPlace.Add(place);
            db.ClimateMonths.AddRange((await db.HomeMonths.AsNoTracking().Where(m => m.HomeId == to.Id).ToListAsync(ct)).Select(m => With(new ClimateMonthEntity(), m)));
        }

        await db.SaveChangesAsync(ct);
    }

    private async Task KeepMonthsAsync(HomeEntity home, CancellationToken ct) => await PutMonthsAsync(home.Id, await db.ClimateMonths.AsNoTracking().ToListAsync(ct), ct);

    private async Task PutMonthsAsync(Guid home, IEnumerable<MonthFacts> months, CancellationToken ct)
    {
        await db.HomeMonths.Where(m => m.HomeId == home).ExecuteDeleteAsync(ct);
        db.HomeMonths.AddRange(months.Select(m => With(new HomeMonthEntity { HomeId = home }, m)));
        await db.SaveChangesAsync(ct);
    }

    private static T With<T>(T to, MonthFacts from) where T : MonthFacts
    {
        (to.Month, to.MeanMinC, to.MeanMaxC, to.MeanRainMm, to.MeanEt0Mm, to.FrostNights) = (from.Month, from.MeanMinC, from.MeanMaxC, from.MeanRainMm, from.MeanEt0Mm, from.FrostNights);
        return to;
    }

    /// <summary>Whoever is putting this place's weather away has it held, and finishes before any of it goes.</summary>
    private Task HoldPlaceAsync(CancellationToken ct) => db.WeatherPlace.AsNoTracking().ForUpdate().ToListAsync(ct);

    private static HomeEntity Nowhere() => new() { Name = "", Town = "", Zone = "" };

    /// <summary>One at a time, and never while someone is saying where home is or its weather is being put away.</summary>
    private async Task<Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction> BeginAsync(CancellationToken ct)
    {
        var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.TakeTurnAsync(WeatherStore.Turn, ct);
        return transaction;
    }
}
