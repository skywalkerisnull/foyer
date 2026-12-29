using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Web;

namespace Foyer.Tests;

/// <summary>Stands in for the weather service: invented weather in the shape it answers with, and what it was asked.</summary>
public sealed class WeatherSource : HttpMessageHandler
{
    public ConcurrentQueue<HttpRequestMessage> Asked { get; } = new();

    /// <summary>What it says in place of the weather.</summary>
    public (HttpStatusCode Status, string Text)? Instead { get; set; }

    /// <summary>Every hour's temperature.</summary>
    public double Temperature { get; set; } = 21.5;

    /// <summary>Every hour's rain.</summary>
    public double Rain { get; set; } = 0.5;

    /// <summary>Every hour's gusts, in km/h.</summary>
    public double Gust { get; set; } = 25.6;

    /// <summary>Every hour's wind, in km/h.</summary>
    public double Wind { get; set; } = 12.3;

    /// <summary>Null: it doesn't give any.</summary>
    public double? Humidity { get; set; } = 55;

    /// <summary>Something that happens while it's thinking.</summary>
    public Func<Task>? Meanwhile { get; set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Asked.Enqueue(request);
        if (Meanwhile is { } meanwhile) await meanwhile();
        var (status, text) = Instead ?? (HttpStatusCode.OK, request.RequestUri!.AbsolutePath == "/v1/archive" ? Past(HttpUtility.ParseQueryString(request.RequestUri.Query)) : Forecast(DateTimeOffset.UtcNow));
        return new HttpResponseMessage(status) { Content = new StringContent(text, Encoding.UTF8, "application/json") };
    }

    /// <summary>A week back, today and a week on, from midnight in UTC.</summary>
    public string Forecast(DateTimeOffset now)
    {
        const int Hours = 15 * 24;
        var first = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero).AddDays(-7);
        object Each(double? figure) => Enumerable.Repeat(figure, Hours);
        return JsonSerializer.Serialize(new
        {
            latitude = -30.0, longitude = 150.0, generationtime_ms = 0.2, utc_offset_seconds = 0, timezone = "GMT", timezone_abbreviation = "GMT", elevation = 400.0, hourly_units = new { time = "unixtime" },
            hourly = new Dictionary<string, object>
            {
                ["time"] = Enumerable.Range(0, Hours).Select(h => first.AddHours(h).ToUnixTimeSeconds()), ["temperature_2m"] = Each(Temperature), ["relative_humidity_2m"] = Each(Humidity), ["dew_point_2m"] = Each(12.1),
                ["precipitation"] = Each(Rain), ["precipitation_probability"] = Each(20), ["wind_speed_10m"] = Each(Wind), ["wind_gusts_10m"] = Each(Gust), ["wind_direction_10m"] = Each(180), ["cloud_cover"] = Each(40),
                ["et0_fao_evapotranspiration"] = Each(0.2), ["soil_temperature_6cm"] = Each(19.4),
            },
        });
    }

    /// <summary>Ten years of a place with ten frosty nights each July, and 2 mm of rain a day.</summary>
    private static string Past(System.Collections.Specialized.NameValueCollection asked)
    {
        DateOnly Day(string name) => DateOnly.ParseExact(asked[name]!, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var days = Enumerable.Range(0, Day("end_date").DayNumber - Day("start_date").DayNumber + 1).Select(Day("start_date").AddDays).ToList();
        return JsonSerializer.Serialize(new
        {
            daily = new Dictionary<string, object>
            {
                ["time"] = days.Select(d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), ["temperature_2m_min"] = days.Select(d => d is { Month: 7, Day: >= 11 and <= 20 } ? 1.0 : 9.0),
                ["temperature_2m_max"] = days.Select(_ => 24.0), ["precipitation_sum"] = days.Select(_ => 2.0), ["et0_fao_evapotranspiration"] = days.Select(_ => 4.0),
            },
        });
    }
}
