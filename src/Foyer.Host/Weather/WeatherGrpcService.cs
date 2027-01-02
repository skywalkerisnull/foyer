using System.Globalization;
using Foyer.Host.Connections;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Infrastructure;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Said = Foyer.Contracts.Home.V1;

namespace Foyer.Host.Weather;

[Authorize(Policy = Policies.Member)]
internal sealed class WeatherGrpcService(WeatherStore store, HouseWeather house, ConnectionStore connections, HomeDbContext db, PersonDirectory people, TimeProvider clock, IZones zones) : Said.WeatherService.WeatherServiceBase
{
    private const int MostDays = 60;

    public override async Task<Said.GetWeatherResponse> GetWeather(Said.GetWeatherRequest request, ServerCallContext context)
    {
        var errors = new Dictionary<string, string>();
        var (from, to) = (Day(request.From, "from", errors) ?? store.Today.AddDays(-1), Day(request.To, "to", errors) ?? store.Today.AddDays(6));
        if (errors.Count == 0 && (to < from || to.DayNumber - from.DayNumber >= MostDays)) errors["to"] = $"On or after the first day, and no more than {MostDays} days.";
        if (errors.Count > 0) throw RpcErrors.Invalid(errors);
        if (await store.GetAsync(from, to, context.CancellationToken) is not { } weather) return new();
        var age = clock.GetUtcNow() - weather.Oldest;
        return new()
        {
            HasPlace = true, Town = weather.Town, Climate = (Said.Climate)weather.Climate, FetchedAt = Moment(weather.Oldest), HoursFetchedAt = Moment(weather.HoursAt), DaysFetchedAt = Moment(weather.FetchedAt), AgeMinutes = (int)(age?.TotalMinutes ?? 0), Stale = age > HomeWeather.Stale,
            Hours = { weather.Hours.Select(ToContract) }, Days = { weather.Days.Select(ToContract) },
            Usual = { weather.Usual.Select(m => new Said.ClimateMonth { Month = m.Month, MeanMinC = m.MeanMinC, MeanMaxC = m.MeanMaxC, MeanRainMm = m.MeanRainMm, MeanEt0Mm = m.MeanEt0Mm, FrostNights = m.FrostNights }) },
            UsualFirstFrost = MonthDay(weather.FirstFrost), UsualLastFrost = MonthDay(weather.LastFrost), Credit = weather.Credit, CreditUrl = weather.CreditUrl, Latitude = weather.Latitude,
            Source = (Said.WeatherSourceKind)((await store.PlaceAsync(context.CancellationToken))?.Source ?? 0), Trouble = weather.Trouble,
        };
    }

    [OnlyReads("A question, posted so that its words are in no address.")]
    [Authorize(Policy = Policies.Adult)]
    public override Task<Said.FindTownsResponse> FindTowns(Said.FindTownsRequest request, ServerCallContext context)
    {
        var starts = request.Starts.Trim();
        if (starts.Length < Towns.Fewest) throw RpcErrors.Invalid("starts", "Type two letters or more.");
        Func<string, bool>? first = request.HomeClockFirst ? z => Moving.MoveRules.Differs(Zones.Find(z)!, zones.Home, clock.GetUtcNow()) is null : null;
        return Task.FromResult(new Said.FindTownsResponse
        {
            Towns = { Towns.Starting(starts, first).Select(t => new Said.Town { Id = t.Id, Name = t.Name, State = t.State, Latitude = t.LatitudeTenths / 10.0, Longitude = t.LongitudeTenths / 10.0, ElevationM = t.ElevationM, TimeZone = t.Zone }) },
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
        var (first, last) = (Frost(request.FirstFrost, "first_frost", errors), Frost(request.LastFrost, "last_frost", errors));
        if ((first is null) != (last is null)) errors.TryAdd(first is null ? "first_frost" : "last_frost", "Give both, or neither.");
        if (errors.Count > 0) throw RpcErrors.Invalid(errors);

        // The same town chosen again keeps the height and climate someone put right.
        var (latitude, longitude) = known is null ? (WeatherRules.Tenths(request.Latitude), WeatherRules.Tenths(request.Longitude)) : (known.LatitudeTenths, known.LongitudeTenths);
        var there = await store.PlaceAsync(ct) is { } now && (now.LatitudeTenths, now.LongitudeTenths) == (latitude, longitude) ? now : null;
        var same = known is null ? null : there;
        var typed = request.HasFirstFrost || request.HasLastFrost;
        var me = await people.EnsureAsync(PeopleRules.Read(context.GetHttpContext().User) ?? throw RpcErrors.PermissionDenied("Sign in as someone in the household."), ct);
        await store.SetAsync(new WeatherPlaceEntity
        {
            Town = known is null ? town : $"{known.Name}, {known.State}", LatitudeTenths = latitude, LongitudeTenths = longitude,
            ElevationM = request.HasElevationM ? WeatherRules.Height(request.ElevationM) : same is not null ? same.ElevationM : known?.ElevationM,
            Climate = request.Climate == Said.Climate.Unspecified && same is not null ? same.Climate : (short)request.Climate, SetBy = me.Id,
            OwnFirstFrost = typed ? first : there?.OwnFirstFrost, OwnLastFrost = typed ? last : there?.OwnLastFrost,
        }, await connections.FindAsync(ConnectionStore.HomeAssistant, null, ct) is null ? WeatherPlaceEntity.OpenMeteo : WeatherPlaceEntity.NotChosen, ct);
        return new() { Place = await PlaceAsync(ct) };
    }

    [Authorize(Policy = Policies.Adult)]
    public override async Task<Said.GetHouseWeatherResponse> GetHouseWeather(Said.GetHouseWeatherRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        if (await connections.FindAsync(ConnectionStore.HomeAssistant, null, ct) is null) return new();
        try
        {
            var offer = await house.OfferAsync(ct);
            var answer = new Said.GetHouseWeatherResponse { Connected = true, Weathers = { Of(offer.Weathers) }, Rain = { Of(offer.Rain) }, Wind = { Of(offer.Wind) }, Temperature = { Of(offer.Temperature) }, Humidity = { Of(offer.Humidity) } };
            if (offer is { LatitudeTenths: { } latitude, LongitudeTenths: { } longitude }) answer.Place = new() { Name = offer.Name[..Math.Min(offer.Name.Length, 80)], Latitude = latitude / 10.0, Longitude = longitude / 10.0, ElevationM = offer.ElevationM ?? 0 };
            return answer;
        }
        catch (NoWeatherException ex)
        {
            return new() { Connected = true, Trouble = ex.Message };
        }

        static IEnumerable<Said.HouseThing> Of(IEnumerable<Thing> things) => things.Select(t => new Said.HouseThing { Id = t.Id, Name = t.Name });
    }

    [Authorize(Policy = Policies.Adult)]
    public override async Task<Said.SetWeatherSourceResponse> SetWeatherSource(Said.SetWeatherSourceRequest request, ServerCallContext context)
    {
        var (said, ct) = (request.Source ?? new(), context.CancellationToken);
        if (await store.PlaceAsync(ct) is not { } place) throw RpcErrors.Invalid("kind", "Say where home is first.");
        if (said.Kind is not (Said.WeatherSourceKind.OpenMeteo or Said.WeatherSourceKind.HomeAssistant)) throw RpcErrors.Invalid("kind", "Choose where the weather comes from.");
        var to = new WeatherPlaceEntity { Town = place.Town, Source = (short)said.Kind };
        if (said.Kind == Said.WeatherSourceKind.HomeAssistant)
        {
            HouseOffer offer;
            try
            {
                offer = await house.OfferAsync(ct);
            }
            catch (NoWeatherException ex)
            {
                throw RpcErrors.Invalid("kind", ex.Message);
            }

            var errors = new Dictionary<string, string>();
            string? One(string id, IReadOnlyList<Thing> of, string field)
            {
                if (id.Length > 0 && of.All(t => t.Id != id)) errors[field] = "Home Assistant doesn't have that, or in a unit Foyer doesn't know. Choose another.";
                return id.Length > 0 ? id : null;
            }

            (to.HouseWeather, to.FillIn) = (One(said.Weather, offer.Weathers, "weather"), said.FillIn);
            if (to.HouseWeather is null) errors["weather"] = "Choose one of Home Assistant's forecasts.";
            (to.RainSensor, to.WindSensor, to.GustSensor) = (One(said.RainSensor, offer.Rain, "rain_sensor"), One(said.WindSensor, offer.Wind, "wind_sensor"), One(said.GustSensor, offer.Wind, "gust_sensor"));
            (to.TemperatureSensor, to.HumiditySensor) = (One(said.TemperatureSensor, offer.Temperature, "temperature_sensor"), One(said.HumiditySensor, offer.Humidity, "humidity_sensor"));
            if (errors.Count > 0) throw RpcErrors.Invalid(errors);
        }

        if (!await store.SetSourceAsync(to, ct)) throw RpcErrors.Invalid("kind", "Say where home is first.");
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
            FirstFrost = MonthDay(p.UsualFirstFrost), LastFrost = MonthDay(p.UsualLastFrost), OwnFrosts = p.OwnFirstFrost is not null, Trouble = p.Trouble, Missing = { p.LastOkAt is null ? [] : await store.MissingAsync(ct) },
            Source = new()
            {
                Kind = (Said.WeatherSourceKind)p.Source, Weather = p.HouseWeather ?? "", RainSensor = p.RainSensor ?? "", WindSensor = p.WindSensor ?? "", GustSensor = p.GustSensor ?? "", TemperatureSensor = p.TemperatureSensor ?? "",
                HumiditySensor = p.HumiditySensor ?? "", FillIn = p.FillIn,
            }, SetBy = await db.People.Where(x => x.Id == p.SetBy).Select(x => x.Name).FirstOrDefaultAsync(ct) ?? "", Sent = p.AsksOpenMeteo ? WeatherRules.Sent(p) : "",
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
        var day = new Said.WeatherDay { Day = d.Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), Forecast = d.Forecast, Sunrise = Moment(d.Sunrise), Sunset = Moment(d.Sunset), Et0Rough = d.Et0Rough };
        if (d.MinC is { } min) day.MinC = min;
        if (d.MaxC is { } max) day.MaxC = max;
        if (d.RainMm is { } rain) day.RainMm = rain;
        if (d.Et0Mm is { } drying) day.Et0Mm = drying;
        if (d.GustKmh is { } gust) day.GustKmh = gust;
        return day;
    }

    private static string Moment(DateTimeOffset? at) => at?.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture) ?? "";
    private static DateOnly? Frost(string said, string field, Dictionary<string, string> errors)
    {
        if (said.Length == 0) return null;
        if (DateOnly.TryParseExact("2000-" + said, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)) return day;
        errors[field] = "Give a day and month.";
        return null;
    }

    private static string MonthDay(DateOnly? day) => day?.ToString("MM-dd", CultureInfo.InvariantCulture) ?? "";

    private static DateOnly? Day(string said, string field, Dictionary<string, string> errors)
    {
        if (said.Length == 0) return null;
        if (DateOnly.TryParseExact(said, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) && day.Year is >= 2000 and < 2200) return day;
        errors[field] = "Give a date.";
        return null;
    }
}
