using System.Globalization;
using Foyer.Host.Data;

namespace Foyer.Host.Weather;

/// <summary>A day that's past.</summary>
internal sealed record PastDay(DateOnly Day, decimal? MinC, decimal? MaxC, decimal? RainMm, decimal? Et0Mm);

/// <summary>What a place is usually like, from its own past.</summary>
internal sealed record UsualWeather(IReadOnlyList<ClimateMonthEntity> Months, DateOnly? FirstFrost, DateOnly? LastFrost);

/// <summary>Usual frosts, and which climate a place looks like. The lines between climates are ours, a suggestion an adult confirms.</summary>
internal static class ClimateRules
{
    /// <summary>A night colder than this is what the Bureau of Meteorology's frost maps count. It's the air's: grass and leaves are colder.</summary>
    public const decimal Frosty = 2;

    private const int FrostyYears = 3;

    /// <summary>The year only makes it a date, and has a 29 February.</summary>
    private const int AnyYear = 2000;

    public static string Name(Climate climate) => climate switch
    {
        Climate.Tropical => "Tropical", Climate.Subtropical => "Subtropical", Climate.WarmTemperate => "Warm temperate", Climate.CoolTemperate => "Cool temperate", Climate.Arid => "Arid", _ => "Not known yet",
    };

    public static bool IsFrosty(decimal? min) => min < Frosty;

    public static UsualWeather Usual(IReadOnlyList<PastDay> days, bool south)
    {
        var years = days.Select(d => d.Day.Year).Distinct().Count();
        var months = days.GroupBy(d => d.Day.Month).OrderBy(m => m.Key).Select(m => new ClimateMonthEntity
        {
            Month = (short)m.Key, MeanMinC = Mean(m.Select(d => d.MinC), 1), MeanMaxC = Mean(m.Select(d => d.MaxC), 1), MeanEt0Mm = Mean(m.Select(d => d.Et0Mm), 2),
            MeanRainMm = Math.Round(m.Sum(d => d.RainMm ?? 0) / years, 1), FrostNights = Math.Round((decimal)m.Count(d => IsFrosty(d.MinC)) / years, 1),
        }).ToList();
        // Where a frosty night is hardly ever, there's no usual time for one.
        var (first, last) = months.Sum(m => m.FrostNights) < 1 ? (null, null) : Frosts(days, south);
        return new(months, first, last);
    }

    /// <summary>The middle of the years' first and last frosty nights, in the cold part of the year: March to November, or September to May in the north. Null for a place with fewer than three such years.</summary>
    public static (DateOnly? First, DateOnly? Last) Frosts(IReadOnlyList<PastDay> days, bool south)
    {
        if (days.Count == 0) return (null, null);
        var (from, to) = (days.Min(d => d.Day), days.Max(d => d.Day));
        var seasons = Enumerable.Range(from.Year, to.Year - from.Year + 1).Select(y => south ? (Begins: new DateOnly(y, 3, 1), Ends: new DateOnly(y, 11, 30)) : (Begins: new DateOnly(y, 9, 1), Ends: new DateOnly(y + 1, 5, 31)))
            .Where(s => s.Begins >= from && s.Ends <= to)
            .Select(s => (s.Begins, Nights: days.Where(d => d.Day >= s.Begins && d.Day <= s.Ends && IsFrosty(d.MinC)).Select(d => d.Day.DayNumber - s.Begins.DayNumber).ToList()))
            .Where(s => s.Nights.Count > 0).ToList();
        if (seasons.Count < FrostyYears) return (null, null);
        var begins = new DateOnly(AnyYear, south ? 3 : 9, 1);
        DateOnly Middle(IEnumerable<int> of)
        {
            var sorted = of.Order().ToList();
            var there = begins.AddDays((sorted[(sorted.Count - 1) / 2] + sorted[sorted.Count / 2]) / 2);
            return new(AnyYear, there.Month, there.Day);
        }

        return (Middle(seasons.Select(s => s.Nights.Min())), Middle(seasons.Select(s => s.Nights.Max())));
    }

    /// <summary>What it looks like, and why in a few words.</summary>
    public static (Climate Climate, string Why) Suggest(IReadOnlyList<ClimateMonthEntity> months)
    {
        if (months.Count == 0) return (Climate.Unknown, "");
        var (rain, coldest, frosts) = (months.Sum(m => m.MeanRainMm), months.Min(m => m.MeanMinC), months.Sum(m => m.FrostNights));
        if (rain < 300) return (Climate.Arid, string.Create(CultureInfo.InvariantCulture, $"About {rain:0} mm of rain a year."));
        if (coldest >= 15) return (Climate.Tropical, string.Create(CultureInfo.InvariantCulture, $"Nights in its coldest month are about {coldest:0}°."));
        var why = frosts < 1 ? "Hardly ever a frosty night." : string.Create(CultureInfo.InvariantCulture, $"About {frosts:0} frosty {(Math.Round(frosts) == 1 ? "night" : "nights")} a year.");
        return (frosts < 3 ? Climate.Subtropical : frosts <= 30 ? Climate.WarmTemperate : Climate.CoolTemperate, why);
    }

    private static decimal Mean(IEnumerable<decimal?> of, int places) => Math.Round(of.Average() ?? 0, places);
}
