namespace Potager.Rules;

/// <summary>What can stand in the way of spraying, in the order it's said.</summary>
public enum SprayRule { Light, Windy, Still, Gusty, Hot, HotDay, Damp, Dry, Rain }

/// <param name="WindKmh">Up to this, by the forecast.</param>
/// <param name="GustKmh">Up to this.</param>
/// <param name="RainFreeHours">Without rain afterwards.</param>
/// <param name="LabelMaxC">The label's own "not above", for the whole of the day.</param>
public sealed record SprayLimits(int WindKmh, int GustKmh, int RainFreeHours, int? LabelMaxC = null);

/// <summary>An hour from <paramref name="At"/>, held against the rules.</summary>
/// <param name="Fails">What stands in the way.</param>
/// <param name="Missing">What the forecast doesn't give, where nothing it does give stands in the way already.</param>
public sealed record SprayTime(DateTimeOffset At, IReadOnlyList<SprayRule> Fails, IReadOnlyList<string> Missing, WeatherHour? Weather = null, double? GustKmh = null)
{
    /// <summary>Null: can't say.</summary>
    public bool? Suits => Fails.Count > 0 ? false : Missing.Count > 0 ? null : true;
}

/// <summary>Hours in a row that look suitable.</summary>
public readonly record struct SpraySpell(DateTimeOffset From, DateTimeOffset To);

/// <summary>
/// Whether the weather looks suitable for spraying. Where each figure is from, and which are our own: docs/potager/spraying.md. Nothing here knows any product, and none is suggested: the family's own label decides.
/// </summary>
public static class SprayRules
{
    public const int WindLeast = 3, WindMost = 15, DeltaLeast = 2, DeltaMost = 8, HotFrom = 30;

    /// <summary>Ours: rain is this much in an hour, or this likely.</summary>
    public const double Rain = 0.2;
    public const int RainChance = 40;

    /// <summary>Ours: how long after sunrise and before sunset still air may hold spray and carry it off.</summary>
    public static readonly TimeSpan Edge = TimeSpan.FromHours(2);

    /// <summary>How far ahead is looked, and how many windows are given.</summary>
    public const int Hours = 72, Windows = 3;

    /// <summary>What a forecast's wind, at ten metres, is at two: FAO-56, equation 47.</summary>
    public static double AtTwoMetres(double kmh) => kmh * 4.87 / Math.Log(67.8 * 10 - 5.42);

    /// <summary>How far the air is from damp: the temperature less the wet bulb's, by Stull (2011), which is good for a humidity of 5 to 99%.</summary>
    public static double DeltaT(double celsius, double humidity)
    {
        var damp = Math.Clamp(humidity, 5, 99);
        return celsius - (celsius * Math.Atan(0.151977 * Math.Sqrt(damp + 8.313659)) + Math.Atan(celsius + damp) - Math.Atan(damp - 1.676331) + 0.00391838 * Math.Pow(damp, 1.5) * Math.Atan(0.023101 * damp) - 4.686035);
    }

    /// <summary>Each hour from the one that's on now.</summary>
    /// <param name="weather">Fresh: the caller looks at its age.</param>
    public static IReadOnlyList<SprayTime> Assess(HomeWeather weather, DateTimeOffset now, TimeZoneInfo home, SprayLimits limits)
    {
        var hours = weather.Hours.DistinctBy(h => h.At).ToDictionary(h => h.At);
        var days = weather.Days.DistinctBy(d => d.Day).ToDictionary(d => d.Day);
        var first = new DateTimeOffset(now.UtcTicks / TimeSpan.TicksPerHour * TimeSpan.TicksPerHour, TimeSpan.Zero);
        return [.. Enumerable.Range(0, Hours).Select(h => Hour(first.AddHours(h)))];

        SprayTime Hour(DateTimeOffset at)
        {
            var (fails, missing) = (new List<SprayRule>(), new List<string>());
            var its = hours.GetValueOrDefault(at);
            // Rain and gusts are kept with the end of their hour.
            var next = hours.GetValueOrDefault(at.AddHours(1));
            var day = days.GetValueOrDefault(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, home).DateTime));

            void Look(bool known, string what, params (bool Bad, SprayRule Rule)[] rules)
            {
                if (!known) missing.Add(what);
                else fails.AddRange(rules.Where(r => r.Bad).Select(r => r.Rule));
            }

            Look(day is { Sunrise: not null, Sunset: not null }, "sunrise and sunset", (at < day?.Sunrise + Edge || at.AddHours(1) > day?.Sunset - Edge, SprayRule.Light));
            Look(its?.WindKmh is not null, "wind", (its?.WindKmh > limits.WindKmh, SprayRule.Windy), (AtTwoMetres(its?.WindKmh ?? 0) < WindLeast, SprayRule.Still));
            Look(next?.GustKmh is not null, "gusts", (next?.GustKmh > limits.GustKmh, SprayRule.Gusty));
            Look(its?.TemperatureC is not null, "temperature", (its?.TemperatureC > HotFrom, SprayRule.Hot));
            if (limits.LabelMaxC is { } most) Look(day?.MaxC is not null, "the day's highest temperature", (day?.MaxC > most, SprayRule.HotDay));
            if (its?.HumidityPct is not { } humidity) missing.Add("humidity");
            else if (its.TemperatureC is { } degrees) Look(true, "", (DeltaT(degrees, humidity) < DeltaLeast, SprayRule.Damp), (DeltaT(degrees, humidity) > DeltaMost, SprayRule.Dry));

            // The hour itself, and those the label asks for after it.
            List<WeatherHour?> after = [.. Enumerable.Range(1, limits.RainFreeHours + 1).Select(h => hours.GetValueOrDefault(at.AddHours(h)))];
            if (after.Any(h => h?.RainMm >= Rain || h?.RainChancePct >= RainChance)) fails.Add(SprayRule.Rain);
            else
            {
                if (after.Any(h => h is null)) missing.Add("rain far enough ahead");
                if (after.Any(h => h is { RainMm: null })) missing.Add("rain");
                if (after.Any(h => h is { RainChancePct: null })) missing.Add("the chance of rain");
            }

            return new(at, [.. fails.Order()], fails.Count > 0 ? [] : missing, its, next?.GustKmh);
        }
    }

    public static IReadOnlyList<SpraySpell> In(IEnumerable<SprayTime> times)
    {
        var windows = new List<SpraySpell>();
        foreach (var time in times.Where(t => t.Suits == true))
        {
            if (windows.Count > 0 && windows[^1].To == time.At) windows[^1] = windows[^1] with { To = time.At.AddHours(1) };
            else windows.Add(new(time.At, time.At.AddHours(1)));
        }

        return windows;
    }

    /// <summary>What stood in the way most, by day: night always does. Null when nothing did.</summary>
    public static SprayRule? Mostly(IEnumerable<SprayTime> times) =>
        times.Where(t => !t.Fails.Contains(SprayRule.Light)).SelectMany(t => t.Fails).GroupBy(r => r).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).Select(g => (SprayRule?)g.Key).FirstOrDefault();

    /// <summary>What the forecast lacks by day, the most often lacking first.</summary>
    public static IReadOnlyList<string> Missing(IEnumerable<SprayTime> times) => [.. times.SelectMany(t => t.Missing).GroupBy(m => m).OrderByDescending(g => g.Count()).Select(g => g.Key)];

    /// <summary>In a few words, after "Mostly".</summary>
    public static string Word(SprayRule rule) => rule switch
    {
        SprayRule.Light => "too near sunrise or sunset", SprayRule.Windy => "too windy", SprayRule.Still => "too still", SprayRule.Gusty => "too gusty", SprayRule.Hot => "too hot", SprayRule.HotDay => "too hot a day for the label",
        SprayRule.Damp => "too damp", SprayRule.Dry => "too dry", _ => "rain about",
    };
}
