namespace Potager.Rules;

/// <summary>What can stand in the way of spraying, in the order it's said.</summary>
public enum SprayRule { Light, Windy, Still, Gusty, Hot, HotDay, Damp, Dry, Rain }

/// <param name="WindKmh">Up to this, by the forecast.</param>
/// <param name="GustKmh">Up to this.</param>
/// <param name="RainFreeHours">Without rain afterwards.</param>
/// <param name="LabelMaxC">The label's own "not above", for the whole of the day.</param>
public sealed record SprayLimits(int WindKmh, int GustKmh, int RainFreeHours, int? LabelMaxC = null);

/// <summary>The most and the least of each figure at either end of the hour. The wind is the forecast's, or a sensor's at home where that's stricter.</summary>
/// <param name="StillKmh">The least wind, at two metres.</param>
public readonly record struct Worst(double? WindKmh, double? StillKmh, double? GustKmh, double? Celsius, double? DampDelta, double? DryDelta);

/// <summary>An hour from <paramref name="At"/>, held against the rules.</summary>
/// <param name="Fails">What stands in the way.</param>
/// <param name="Missing">What the forecast doesn't give, where nothing it does give stands in the way already.</param>
public sealed record SprayTime(DateTimeOffset At, IReadOnlyList<SprayRule> Fails, IReadOnlyList<string> Missing, Worst Worst = default)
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

    /// <summary>Ours: rain is this much over the hours it must stay dry, or this likely in any of them.</summary>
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
        var hottest = weather.Hours.Where(h => h.TemperatureC is not null).GroupBy(h => DayOf(h.At)).ToDictionary(d => d.Key, d => d.Max(h => h.TemperatureC));
        var first = new DateTimeOffset(now.UtcTicks / TimeSpan.TicksPerHour * TimeSpan.TicksPerHour, TimeSpan.Zero);
        return [.. Enumerable.Range(0, Hours).Select(h => Hour(first.AddHours(h)))];

        DateOnly DayOf(DateTimeOffset at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, home).DateTime);

        SprayTime Hour(DateTimeOffset at)
        {
            var (fails, missing) = (new List<SprayRule>(), new List<string>());
            var its = hours.GetValueOrDefault(at);
            // Rain and gusts are kept with the end of their hour.
            var next = hours.GetValueOrDefault(at.AddHours(1));
            var day = days.GetValueOrDefault(DayOf(at));

            // What happens in the hour is between its ends.
            WeatherHour?[] ends = [its, next];
            double?[] winds = [.. ends.SelectMany(e => new[] { e?.WindKmh, e?.ForecastWindKmh })];
            double?[] deltas = [.. ends.Select(e => e is { TemperatureC: { } t, HumidityPct: { } h } ? DeltaT(t, h) : (double?)null)];
            var worst = new Worst(winds.Max(), winds.Min() is { } least ? AtTwoMetres(least) : null, next?.GustKmh, ends.Max(e => e?.TemperatureC), deltas.Min(), deltas.Max());

            // Either end can say no; only both can say yes.
            void Ends(Func<WeatherHour, bool> known, string what, params (bool Bad, SprayRule Rule)[] rules)
            {
                fails.AddRange(rules.Where(r => r.Bad).Select(r => r.Rule));
                if (!ends.All(e => e is not null && known(e))) missing.Add(what);
            }

            void Look(bool known, string what, params (bool Bad, SprayRule Rule)[] rules)
            {
                if (!known) missing.Add(what);
                else fails.AddRange(rules.Where(r => r.Bad).Select(r => r.Rule));
            }

            Look(day is { Sunrise: not null, Sunset: not null }, "sunrise and sunset", (at < day?.Sunrise + Edge || at.AddHours(1) > day?.Sunset - Edge, SprayRule.Light));
            Ends(e => e.WindKmh is not null, "wind", (worst.WindKmh > limits.WindKmh, SprayRule.Windy), (worst.StillKmh < WindLeast, SprayRule.Still));
            Look(next?.GustKmh is not null, "gusts", (next?.GustKmh > limits.GustKmh, SprayRule.Gusty));
            Ends(e => e.TemperatureC is not null, "temperature", (worst.Celsius > HotFrom, SprayRule.Hot));
            if (limits.LabelMaxC is { } most)
            {
                // A forecast's day and its hours needn't agree.
                if (day?.MaxC > most || hottest.TryGetValue(DayOf(at), out var top) && top > most) fails.Add(SprayRule.HotDay);
                else if (day?.MaxC is null) missing.Add("the day's highest temperature");
            }

            Ends(e => e.HumidityPct is not null, "humidity", (worst.DampDelta < DeltaLeast, SprayRule.Damp), (worst.DryDelta > DeltaMost, SprayRule.Dry));

            // The hour itself, and those the label asks for after it.
            List<WeatherHour?> after = [.. Enumerable.Range(1, limits.RainFreeHours + 1).Select(h => hours.GetValueOrDefault(at.AddHours(h)))];
            if (after.Sum(h => h?.RainMm ?? 0) >= Rain - 1e-9 || after.Any(h => h?.RainChancePct >= RainChance)) fails.Add(SprayRule.Rain);
            else
            {
                if (after.Any(h => h is null)) missing.Add("rain far enough ahead");
                if (after.Any(h => h is { RainMm: null })) missing.Add("rain");
                if (after.Any(h => h is { RainChancePct: null })) missing.Add("the chance of rain");
            }

            return new(at, [.. fails.Order()], fails.Count > 0 ? [] : missing, worst);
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

    /// <summary>With as many decimals as show which side of its limit it's on: 15.2 is over 15, and never "15, over 15".</summary>
    public static string Beside(double figure, double limit, int decimals = 0)
    {
        for (; decimals < 6 && figure != limit && Math.Sign(Math.Round(figure, decimals, MidpointRounding.AwayFromZero) - limit) != Math.Sign(figure - limit); decimals++) { }
        return figure.ToString("F" + decimals, System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>"9 am", "noon", "6:30 am"; "09:00", "12:00", "06:30" for whoever has the 24-hour clock.</summary>
    /// <param name="at">By the clock at home.</param>
    public static string Clock(DateTimeOffset at) => at is { Hour: 12, Minute: 0 } && !Wording.Is24Hours ? "noon"
        : at.ToString(at.Minute == 0 ? Wording.Hour : Wording.Time, System.Globalization.CultureInfo.InvariantCulture).ToLowerInvariant();

    /// <summary>"3 pm on Tuesday": whoever reads it may be reading an old page.</summary>
    public static string Until(DateTimeOffset at) => $"{Clock(at)} on {at.ToString("dddd", System.Globalization.CultureInfo.GetCultureInfo("en-AU"))}";

    /// <summary>"tomorrow, Wednesday", for the same reason.</summary>
    public static string Day(DateOnly day, DateOnly today) => JobRules.Day(day, today) + (Math.Abs(day.DayNumber - today.DayNumber) < 2 ? day.ToString(", dddd", System.Globalization.CultureInfo.GetCultureInfo("en-AU")) : "");

    /// <summary>In a few words, after "Mostly".</summary>
    public static string Word(SprayRule rule) => rule switch
    {
        SprayRule.Light => "too near sunrise or sunset", SprayRule.Windy => "too windy", SprayRule.Still => "too still", SprayRule.Gusty => "too gusty", SprayRule.Hot => "too hot", SprayRule.HotDay => "too hot a day for the label",
        SprayRule.Damp => "too damp", SprayRule.Dry => "too dry", _ => "rain about",
    };
}
