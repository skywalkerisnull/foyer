using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Foyer.Tests;
using Microsoft.Extensions.Http;

namespace Foyer.Pictures;

/// <summary>Every request that would leave this machine comes here instead: made-up weather, two made-up calendars and a model that says what it's told to. Anything else is refused.</summary>
internal sealed class Outside(MockGateway gateway) : IHttpMessageHandlerBuilderFilter
{
    public Action<HttpMessageHandlerBuilder> Configure(Action<HttpMessageHandlerBuilder> next) => builder =>
    {
        next(builder);
        builder.AdditionalHandlers.Insert(0, new Door(gateway));
    };

    private sealed class Door(MockGateway gateway) : DelegatingHandler
    {
        private readonly HttpMessageInvoker model = new(gateway);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var to = request.RequestUri!;
            if (to.IsLoopback) return await base.SendAsync(request, ct);
            if (to.Host == "gateway.example") return await model.SendAsync(request, ct);
            if (to.Host == "calendars.example") return Say(Calendars.Of(to.AbsolutePath), "text/calendar");
            if (to.Host.EndsWith("open-meteo.com", StringComparison.Ordinal)) return Say(to.AbsolutePath.EndsWith("/archive", StringComparison.Ordinal) ? Sky.Past(to.Query) : Sky.Forecast(DateTimeOffset.UtcNow), "application/json");
            throw new HttpRequestException($"Nothing may be asked of {to.Host} for a picture.");
        }

        private static HttpResponseMessage Say(string text, string type) => new(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, type) };
    }
}

/// <summary>A mild week in a town that isn't, with a wet Saturday in it, in the shape Open-Meteo answers with.</summary>
internal static class Sky
{
    private const int Hours = 15 * 24;
    // From a week ago to a week on, by the home's days: the warmest, the coolest, and how much rain.
    private static readonly (double Most, double Least, double Rain)[] Days =
        [(24, 12, 0), (25, 13, 0), (27, 14, 0), (28, 16, 3.2), (23, 14, 6.4), (24, 12, 0), (26, 13, 0), (27, 14, 0), (29, 16, 0), (24, 16, 14.5), (22, 13, 2.1), (24, 12, 0), (25, 12, 0), (27, 14, 0), (28, 15, 0)];

    public static string Forecast(DateTimeOffset now)
    {
        var first = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero).AddDays(-7);
        var each = Enumerable.Range(0, Hours).Select(h =>
        {
            var (at, day) = (first.AddHours(h + 10), Days[Math.Min((h + 10) / 24, Days.Length - 1)]);
            // Coolest at five, warmest at two.
            var up = Math.Max(0, Math.Sin(Math.PI * (at.Hour - 5) / 18.0));
            var wet = day.Rain > 0 && at.Hour is >= 13 and < 19 ? day.Rain / 6 : 0;
            return (Warm: day.Least + (day.Most - day.Least) * up, Up: up, Wet: wet, Rainy: day.Rain > 0);
        }).ToList();
        object All(Func<(double Warm, double Up, double Wet, bool Rainy), double> of) => each.Select(e => Math.Round(of(e), 1));
        return JsonSerializer.Serialize(new
        {
            latitude = -30.0, longitude = 150.0, generationtime_ms = 0.2, utc_offset_seconds = 0, timezone = "GMT", timezone_abbreviation = "GMT", elevation = 400.0, hourly_units = new { time = "unixtime" },
            hourly = new Dictionary<string, object>
            {
                ["time"] = Enumerable.Range(0, Hours).Select(h => first.AddHours(h).ToUnixTimeSeconds()), ["temperature_2m"] = All(e => e.Warm), ["relative_humidity_2m"] = All(e => Math.Round(85 - 40 * e.Up)), ["dew_point_2m"] = All(e => e.Warm - 8),
                ["precipitation"] = All(e => e.Wet), ["precipitation_probability"] = All(e => e.Wet > 0 ? 80 : e.Rainy ? 40 : 5), ["wind_speed_10m"] = All(e => 6 + 9 * e.Up), ["wind_gusts_10m"] = All(e => 12 + 16 * e.Up), ["wind_direction_10m"] = All(_ => 70),
                ["cloud_cover"] = All(e => e.Rainy ? 85 : 25), ["et0_fao_evapotranspiration"] = All(e => 0.45 * e.Up), ["soil_temperature_6cm"] = All(e => 18 + 3 * e.Up),
            },
        });
    }

    /// <summary>Ten years with warm summers, and frost now and then in July.</summary>
    public static string Past(string query)
    {
        var asked = query.TrimStart('?').Split('&').Select(p => p.Split('=')).ToDictionary(p => p[0], p => p[1]);
        DateOnly Day(string name) => DateOnly.ParseExact(asked[name], "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var days = Enumerable.Range(0, Day("end_date").DayNumber - Day("start_date").DayNumber + 1).Select(Day("start_date").AddDays).ToList();
        static double Summer(DateOnly d) => (1 + Math.Cos(2 * Math.PI * (d.DayOfYear - 15) / 365)) / 2;
        return JsonSerializer.Serialize(new
        {
            daily = new Dictionary<string, object>
            {
                ["time"] = days.Select(d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), ["temperature_2m_min"] = days.Select(d => d is { Month: 7, Day: >= 8 and <= 15 } ? 1.0 : 7 + 12 * Summer(d)),
                ["temperature_2m_max"] = days.Select(d => 19 + 12 * Summer(d)), ["precipitation_sum"] = days.Select(d => d.Day % 4 == 0 ? 3 + 8 * Summer(d) : 0), ["et0_fao_evapotranspiration"] = days.Select(d => 2 + 4 * Summer(d)),
            },
        });
    }
}

/// <summary>What two busy people have on, round Thursday 22 October 2026.</summary>
internal static class Calendars
{
    private static readonly (string First, string? At, int Minutes, string Title, string Where)[] Alex =
    [
        ("2026-10-01", "09:00", 60, "Dentist", "12 High Street"), ("2026-10-05", null, 1, "Public holiday", ""), ("2026-10-08", "18:00", 120, "Choir", "The hall"), ("2026-10-13", "10:00", 90, "Budget review", "Room 4"), ("2026-10-15", "18:00", 120, "Choir", "The hall"), ("2026-10-20", "12:30", 60, "Lunch with Kim", ""),
        ("2026-10-22", "09:30", 60, "Planning day", "Room 4"), ("2026-10-22", "19:30", 90, "Choir", "The hall"), ("2026-10-24", "14:00", 180, "Robin's friend's party", "The skating rink"), ("2026-10-26", null, 3, "Away for work", ""), ("2026-10-29", "18:00", 120, "Choir", "The hall"), ("2026-10-31", "17:00", 180, "Street party", "Our street"),
    ];

    private static readonly (string First, string? At, int Minutes, string Title, string Where)[] Sam =
    [
        ("2026-10-03", "06:30", 90, "Long ride", ""), ("2026-10-06", "15:30", 60, "Ella: swimming", "The pool"), ("2026-10-09", "11:00", 45, "Pip: child health nurse", "The clinic"), ("2026-10-10", "06:30", 90, "Long ride", ""), ("2026-10-13", "15:30", 60, "Ella: swimming", "The pool"), ("2026-10-16", null, 3, "Camping by the lake", "Cedar Bay"),
        ("2026-10-20", "15:30", 60, "Ella: swimming", "The pool"), ("2026-10-22", "11:00", 30, "Call the plumber", ""), ("2026-10-22", "15:10", 30, "School pick-up", "Hill School"), ("2026-10-23", null, 1, "Pupil-free day", ""), ("2026-10-24", "06:30", 90, "Long ride", ""), ("2026-10-27", "15:30", 60, "Ella: swimming", "The pool"), ("2026-10-28", "08:45", 60, "School assembly", "Hill School"),
    ];

    public static string Of(string path)
    {
        var text = new StringBuilder("BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//Made up//EN\r\n");
        foreach (var (e, i) in (path.Contains("alex", StringComparison.Ordinal) ? Alex : Sam).Select((e, i) => (e, i)))
        {
            var day = DateOnly.ParseExact(e.First, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            string Day(DateOnly d) => d.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            string Moment(DateTime at) => at.AddHours(-10).ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
            text.Append(CultureInfo.InvariantCulture, $"BEGIN:VEVENT\r\nUID:{path}-{i}@calendars.example\r\nDTSTAMP:20260901T000000Z\r\n");
            if (e.At is { } time)
            {
                var from = day.ToDateTime(TimeOnly.Parse(time, CultureInfo.InvariantCulture));
                text.Append(CultureInfo.InvariantCulture, $"DTSTART:{Moment(from)}\r\nDTEND:{Moment(from.AddMinutes(e.Minutes))}\r\n");
            }
            else text.Append(CultureInfo.InvariantCulture, $"DTSTART;VALUE=DATE:{Day(day)}\r\nDTEND;VALUE=DATE:{Day(day.AddDays(e.Minutes))}\r\n");
            text.Append(CultureInfo.InvariantCulture, $"SUMMARY:{e.Title}\r\n");
            if (e.Where.Length > 0) text.Append(CultureInfo.InvariantCulture, $"LOCATION:{e.Where}\r\n");
            text.Append("END:VEVENT\r\n");
        }

        return text.Append("END:VCALENDAR\r\n").ToString();
    }
}
