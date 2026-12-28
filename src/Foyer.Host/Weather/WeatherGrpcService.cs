using System.Globalization;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Infrastructure;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Said = Foyer.Contracts.Home.V1;

namespace Foyer.Host.Weather;

[Authorize(Policy = Policies.Member)]
internal sealed class WeatherGrpcService(WeatherStore store, HomeDbContext db, PersonDirectory people, TimeProvider clock) : Said.WeatherService.WeatherServiceBase
{
    private const int MostDays = 60;

    public override async Task<Said.GetWeatherResponse> GetWeather(Said.GetWeatherRequest request, ServerCallContext context)
    {
        var errors = new Dictionary<string, string>();
        var (from, to) = (Day(request.From, "from", errors) ?? store.Today.AddDays(-1), Day(request.To, "to", errors) ?? store.Today.AddDays(6));
        if (errors.Count == 0 && (to < from || to.DayNumber - from.DayNumber >= MostDays)) errors["to"] = $"On or after the first day, and no more than {MostDays} days.";
        if (errors.Count > 0) throw RpcErrors.Invalid(errors);
        if (await store.GetAsync(from, to, context.CancellationToken) is not { } weather) return new();
        var age = clock.GetUtcNow() - weather.FetchedAt;
        return new()
        {
            HasPlace = true, Town = weather.Town, Climate = (Said.Climate)weather.Climate, FetchedAt = Moment(weather.FetchedAt), AgeMinutes = (int)(age?.TotalMinutes ?? 0), Stale = age > HomeWeather.Stale,
            Hours = { weather.Hours.Select(ToContract) }, Days = { weather.Days.Select(ToContract) },
            Usual = { weather.Usual.Select(m => new Said.ClimateMonth { Month = m.Month, MeanMinC = m.MeanMinC, MeanMaxC = m.MeanMaxC, MeanRainMm = m.MeanRainMm, MeanEt0Mm = m.MeanEt0Mm, FrostNights = m.FrostNights }) },
            UsualFirstFrost = MonthDay(weather.FirstFrost), UsualLastFrost = MonthDay(weather.LastFrost), Credit = HomeWeather.Credit, CreditUrl = HomeWeather.CreditUrl, Latitude = weather.Latitude,
        };
    }

    [Authorize(Policy = Policies.Adult)]
    public override Task<Said.FindTownsResponse> FindTowns(Said.FindTownsRequest request, ServerCallContext context)
    {
        var starts = request.Starts.Trim();
        if (starts.Length < Towns.Fewest) throw RpcErrors.Invalid("starts", "Type two letters or more.");
        return Task.FromResult(new Said.FindTownsResponse
        {
            Towns = { Towns.Starting(starts).Select(t => new Said.Town { Id = t.Id, Name = t.Name, State = t.State, Latitude = t.LatitudeTenths / 10.0, Longitude = t.LongitudeTenths / 10.0, ElevationM = t.ElevationM }) },
        });
    }

    [Authorize(Policy = Policies.Adult)]
    public override async Task<Said.GetWeatherPlaceResponse> GetWeatherPlace(Said.GetWeatherPlaceRequest request, ServerCallContext context) => new() { Place = await PlaceAsync(context.CancellationToken) };

    [Authorize(Policy = Policies.Adult)]
    public override async Task<Said.SetWeatherPlaceResponse> SetWeatherPlace(Said.SetWeatherPlaceRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var errors = new Dictionary<string, string>();
        KnownTown? known = null;
        var town = request.Town.Trim();
        if (request.TownId.Length > 0)
        {
            known = Towns.Find(request.TownId);
            if (known is null) errors["town_id"] = "Choose one of the towns.";
        }
        else
        {
            if (!(Math.Abs(request.Latitude) <= 90)) errors["latitude"] = "Between -90 and 90.";
            if (!(Math.Abs(request.Longitude) <= 180)) errors["longitude"] = "Between -180 and 180.";
            if (town.Length is 0 or > 80) errors["town"] = town.Length == 0 ? "Say what to call it." : "Keep it to 80 characters.";
        }

        if (request.HasElevationM && request.ElevationM is < 0 or > 5000) errors["elevation_m"] = "Between 0 and 5000.";
        if (!Enum.IsDefined(request.Climate)) errors["climate"] = "Choose one of the climates.";
        if (errors.Count > 0) throw RpcErrors.Invalid(errors);

        // The same town chosen again keeps the height and climate someone put right.
        var same = known is not null && await store.PlaceAsync(ct) is { } now && (now.LatitudeTenths, now.LongitudeTenths) == (known.LatitudeTenths, known.LongitudeTenths) ? now : null;
        var me = await people.EnsureAsync(PeopleRules.Read(context.GetHttpContext().User) ?? throw RpcErrors.PermissionDenied("Sign in as someone in the household."), ct);
        await store.SetAsync(new WeatherPlaceEntity
        {
            Town = known is null ? town : $"{known.Name}, {known.State}", LatitudeTenths = known?.LatitudeTenths ?? WeatherRules.Tenths(request.Latitude), LongitudeTenths = known?.LongitudeTenths ?? WeatherRules.Tenths(request.Longitude),
            ElevationM = request.HasElevationM ? WeatherRules.Height(request.ElevationM) : same is not null ? same.ElevationM : known?.ElevationM,
            Climate = request.Climate == Said.Climate.Unspecified && same is not null ? same.Climate : (short)request.Climate, SetBy = me.Id,
        }, ct);
        return new() { Place = await PlaceAsync(ct) };
    }

    [Authorize(Policy = Policies.Adult)]
    public override async Task<Said.ClearWeatherPlaceResponse> ClearWeatherPlace(Said.ClearWeatherPlaceRequest request, ServerCallContext context)
    {
        await store.ClearAsync(context.CancellationToken);
        return new();
    }

    private async Task<Said.WeatherPlace?> PlaceAsync(CancellationToken ct)
    {
        if (await store.PlaceAsync(ct) is not { } p) return null;
        var place = new Said.WeatherPlace
        {
            Town = p.Town, Latitude = p.LatitudeTenths / 10.0, Longitude = p.LongitudeTenths / 10.0, Climate = (Said.Climate)p.Climate, Suggested = (Said.Climate)p.SuggestedClimate, SuggestedWhy = ClimateRules.Suggest(await store.UsualAsync(ct)).Why,
            FirstFrost = MonthDay(p.FirstFrost), LastFrost = MonthDay(p.LastFrost), SetBy = await db.People.Where(x => x.Id == p.SetBy).Select(x => x.Name).FirstOrDefaultAsync(ct) ?? "", Sent = WeatherRules.Sent(p),
        };
        if (p.ElevationM is { } metres) place.ElevationM = metres;
        return place;
    }

    private static Said.WeatherHour ToContract(WeatherHour h)
    {
        var hour = new Said.WeatherHour { At = Moment(h.At), Forecast = h.Forecast, Daylight = h.Daylight };
        if (h.TemperatureC is { } temperature) hour.TemperatureC = temperature;
        if (h.HumidityPct is { } humidity) hour.HumidityPct = humidity;
        if (h.DewPointC is { } dew) hour.DewPointC = dew;
        if (h.RainMm is { } rain) hour.RainMm = rain;
        if (h.RainChancePct is { } chance) hour.RainChancePct = chance;
        if (h.WindKmh is { } wind) hour.WindKmh = wind;
        if (h.GustKmh is { } gust) hour.GustKmh = gust;
        if (h.WindFromDeg is { } from) hour.WindFromDeg = from;
        if (h.CloudPct is { } cloud) hour.CloudPct = cloud;
        if (h.Et0Mm is { } drying) hour.Et0Mm = drying;
        if (h.SoilC is { } soil) hour.SoilC = soil;
        return hour;
    }

    private static Said.WeatherDay ToContract(WeatherDay d)
    {
        var day = new Said.WeatherDay { Day = d.Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), Forecast = d.Forecast, Sunrise = Moment(d.Sunrise), Sunset = Moment(d.Sunset) };
        if (d.MinC is { } min) day.MinC = min;
        if (d.MaxC is { } max) day.MaxC = max;
        if (d.RainMm is { } rain) day.RainMm = rain;
        if (d.Et0Mm is { } drying) day.Et0Mm = drying;
        if (d.GustKmh is { } gust) day.GustKmh = gust;
        return day;
    }

    private static string Moment(DateTimeOffset? at) => at?.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture) ?? "";
    private static string MonthDay(DateOnly? day) => day?.ToString("MM-dd", CultureInfo.InvariantCulture) ?? "";

    private static DateOnly? Day(string said, string field, Dictionary<string, string> errors)
    {
        if (said.Length == 0) return null;
        if (DateOnly.TryParseExact(said, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) && day.Year is >= 2000 and < 2200) return day;
        errors[field] = "Give a date.";
        return null;
    }
}
