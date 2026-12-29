using System.Globalization;

namespace Potager.Rules;

/// <summary>Kept in the database: only ever added to.</summary>
public enum FoundLeft : short { NotSaid = 0, Empty = 1, AboutHalf = 2, NearlyFull = 3, ThreeQuarters = 4, Quarter = 5, Full = 6 }

/// <summary>One time it was filled, or its float was read.</summary>
/// <param name="Left">How full it was then, 0 to 1: a fill is to the top.</param>
public sealed record Reading(DateTime At, double Left, bool Filled);

/// <param name="Factor">How much more than the plain sum this one uses, learned from what's found in it.</param>
/// <param name="Unsaid">Nothing has ever been recorded in it, which doesn't mean it's bare: it's counted as full of something grown.</param>
public sealed record WickingBox(double AreaM2, int Litres, double Factor, bool Unsaid = false);

/// <summary>Something that grew in it, and when.</summary>
public sealed record Crop(DateOnly Started, DateOnly? Ready, DateOnly? Finished = null);

/// <summary>What the sum needs of a day's weather. What isn't known is null.</summary>
public sealed record WaterDay(DateOnly Day, double? Et0Mm, double? RainMm, double? MaxC = null, bool Rough = false);

/// <summary>When to have one filled, as the home has it (<see cref="GardenSettings"/>).</summary>
/// <param name="Low">Low from this much of all it holds, 0 to 1.</param>
/// <param name="Sooner">How many days before it's low, or before a hot day. Never less than one before a hot day: after the heat is too late.</param>
/// <param name="HotFrom">What makes a day hot, in degrees.</param>
public sealed record WaterWhen(double Low, int Sooner, double HotFrom)
{
    public static WaterWhen Usual { get; } = new(0.25, 1, 35);
}

/// <param name="Left">Of all it holds, 0 to 1.</param>
/// <param name="FillBy">As many days before it's first low, or before a hot day it wouldn't see out, as the home has it. Never in the past. Null when that's months away.</param>
/// <param name="RainFilled">The last day rain filled it, when there was much to fill.</param>
/// <param name="Drenched">A day in the last two with so much rain that the overflow is worth a look.</param>
/// <param name="Hot">The hot day that brings filling it forward.</param>
/// <param name="Rough">Some of the evapotranspiration was worked out from temperatures alone.</param>
/// <param name="RainUnknown">Nobody said whether it rained.</param>
/// <param name="Assumed">It was counted as planted, with nothing recorded in it.</param>
/// <param name="NoWeather">There was nothing to go by, so days were taken as hot and dry ones.</param>
/// <param name="RainToday">Rain is said for today. It isn't counted until the day's over: nobody says how much of it has fallen.</param>
/// <param name="LowFrom">What counts as low.</param>
public sealed record Level(double Left, DateOnly? FillBy, DateOnly? EmptyOn, DateOnly? RainFilled, DateOnly? Drenched, DateOnly? Hot, bool Rough, bool RainUnknown, bool Assumed = false, bool NoWeather = false, bool RainToday = false, double LowFrom = 0.25)
{
    public bool Low => Left <= LowFrom;
    public bool Empty => Left <= 0;
}

/// <summary>
/// How much is left under a wicking box: what evaporates and what falls, day by day since it was last filled. The sums and where each figure comes from are in
/// its own notes, section 10. It's an estimate, and everything that shows it says so. Where something isn't known, it's taken the way that has the box filled sooner.
/// </summary>
public static class Reservoir
{
    public const double StartingFactor = 1.2, LeastFactor = 0.5, MostFactor = 2.5;
    public const double RainThatCounts = 2, Drenching = 25;
    /// <summary>What evaporates on a hot day where nobody knows better: the most FAO-56's table 2 has for warm, humid places, and in the middle for dry ones.</summary>
    public const double HotDayEt0 = 7;
    private const int Ahead = 90;
    private const double Margin = 0.15;

    /// <param name="usualEt0">For a month, 1 to 12.</param>
    /// <param name="filled">When it held <paramref name="from"/> of all it holds, by the clock at home, as is <paramref name="now"/>.</param>
    public static Level Estimate(WickingBox box, IReadOnlyCollection<Crop> crops, IEnumerable<WaterDay> days, Func<int, double?> usualEt0, DateTime filled, DateTime now, double from = 1, WaterWhen? when = null)
    {
        ArgumentNullException.ThrowIfNull(box);
        ArgumentNullException.ThrowIfNull(usualEt0);
        when ??= WaterWhen.Usual;
        var by = days.GroupBy(d => d.Day).ToDictionary(g => g.Key, g => g.Last());
        var today = DateOnly.FromDateTime(now);
        var known = by.Values.Where(d => d.Et0Mm is not null).ToList();
        var lately = known.Where(d => d.Day <= today && d.Day > today.AddDays(-7)).ToList();
        double? mean = lately.Count > 0 ? lately.Average(d => d.Et0Mm) : known.Count > 0 ? known.Average(d => d.Et0Mm) : null;
        var (last, noWeather) = (known.Count > 0 ? known.Max(d => d.Day) : DateOnly.MinValue, false);
        double? Et0(DateOnly day) => by.GetValueOrDefault(day)?.Et0Mm ?? (day > last ? mean ?? usualEt0(day.Month) : usualEt0(day.Month) ?? mean);

        double full = box.Litres, left = full * from;
        // Each has its own limit. What a small one has been found to use is no less so for being small.
        var factor = box.Factor * Edge(box.AreaM2);
        double? atNow = null;
        DateOnly? low = null, empty = null, rainFilled = null, drenched = null;
        var ends = new Dictionary<DateOnly, double>();
        var (first, rough) = (DateOnly.FromDateTime(filled), false);
        for (var day = first; day <= today.AddDays(Ahead); day = day.AddDays(1))
        {
            var known0 = Et0(day);
            noWeather |= known0 is null;
            var et0 = known0 ?? HotDayEt0;
            var (start, then) = (day == first ? filled.TimeOfDay.TotalDays : 0, left);
            // Only what has surely fallen: a forecast doesn't put off filling it.
            var rain = day < today && by.GetValueOrDefault(day)?.RainMm is >= RainThatCounts and var fell ? fell : 0;
            double After(double end) => Math.Clamp(then - et0 * (box.Unsaid ? Grown : Kc(crops, day)) * factor * box.AreaM2 * (end - start) + rain * box.AreaM2 * (end - start), 0, full);
            if (day == today) atNow = After(Math.Max(start, now.TimeOfDay.TotalDays));
            left = ends[day] = After(1);
            if (day <= today)
            {
                rough |= by.GetValueOrDefault(day)?.Rough ?? false;
                if (rain > 0 && left >= full && then <= 0.85 * full) rainFilled = day;
                if (rain >= Drenching && day >= today.AddDays(-2)) drenched = day;
            }

            if (day < today) continue;
            if (left <= when.Low * full) low ??= day;
            if (left <= 0) empty ??= day;
        }

        // Filled "just now" on a phone whose clock is a little ahead.
        var share = (atNow ?? full * from) / full;
        // A small one may be low the day after it's filled. It's never asked for again the day it was filled to the top, unless it's low by then.
        var soonest = from >= 1 ? Later(first.AddDays(1), today) : today;
        DateOnly? fillBy = share <= when.Low ? today : low is { } lowOn ? Later(lowOn.AddDays(-when.Sooner), soonest) : null;
        // On from one very hot day it would be low the next: filled before it, however late the home has the rest.
        var before = -Math.Max(when.Sooner, 1);
        DateOnly? hot = by.Values.Where(d => d.MaxC >= when.HotFrom && d.Day >= today.AddDays(Math.Min(when.Sooner, 1)) && ends.GetValueOrDefault(d.Day.AddDays(1), full) <= when.Low * full).Select(d => (DateOnly?)d.Day).Min();
        if (hot is { } h && h.AddDays(before) < fillBy) fillBy = Later(h.AddDays(before), soonest);
        return new(share, fillBy, share <= 0 ? today : empty, rainFilled, drenched, hot is { } soon && fillBy <= soon ? hot : null, rough, by.Values.All(d => d.RainMm is null),
            box.Unsaid, noWeather, by.GetValueOrDefault(today)?.RainMm >= RainThatCounts, when.Low);
    }

    /// <summary>
    /// How much more a small one uses for its size: the drier air around it reaches the middle. Nothing more from a square metre, and up to 1.4 at half of one.
    /// </summary>
    public static double Edge(double areaM2) => 1 + 0.4 * Math.Clamp((1 - areaM2) / 0.5, 0, 1);

    /// <summary>
    /// Well above low and with days to go, after rain or a look at its float or a fill nobody recorded: what's been said of it is forgotten, so the next time is said again.
    /// A day to spare, or a forecast that wavers would have it said twice.
    /// </summary>
    public static bool IsWell(Level level, int daysBefore, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(level);
        return level.Left >= level.LowFrom + Margin && (level.FillBy is not { } by || by.AddDays(-daysBefore) > today.AddDays(1));
    }

    /// <summary>Whether what was found is well above low, by the same margin.</summary>
    public static bool IsPlenty(FoundLeft found, double low) => Share(found) >= low + Margin;

    /// <summary>What was found, 0 to 1. Null when nobody looked.</summary>
    public static double? Share(FoundLeft found) => found switch
    {
        FoundLeft.Empty => 0, FoundLeft.Quarter => 0.25, FoundLeft.AboutHalf => 0.5, FoundLeft.ThreeQuarters => 0.75, FoundLeft.NearlyFull => 0.9, FoundLeft.Full => 1, _ => null,
    };

    /// <summary>
    /// The one to learn from: the last time it was surely full, or a float that showed more than it had before, so somebody filled it and never said. What's found is held
    /// against what was used since then and not since the last look, or a big box looked at every day would never have used enough to tell.
    /// </summary>
    /// <param name="readings">The latest last.</param>
    public static int Began(IReadOnlyList<Reading> readings)
    {
        ArgumentNullException.ThrowIfNull(readings);
        var i = readings.Count - 1;
        while (i > 0 && !(readings[i].Filled || readings[i].Left >= 1 || readings[i].Left > readings[i - 1].Left)) i--;
        return i;
    }

    /// <summary>What was found puts its factor right, by half the difference.</summary>
    /// <param name="expected">What the estimate had left just then, by the sum alone since <paramref name="from"/>. Null: it had none.</param>
    /// <param name="from">How full it was at the start.</param>
    public static double Learn(double factor, double? expected, FoundLeft found, TimeSpan since, bool rainFilled, double from = 1)
    {
        // A small one can be near empty in two days, and that teaches as much as a big one's week. Full: filled, or rained on.
        if (Share(found) is not (< 1 and var there) || expected is not { } left || there >= from || since < TimeSpan.FromDays(1) || rainFilled) return factor;
        // Empty is never a near thing, however soon and however little was thought to be used.
        if (found != FoundLeft.Empty && from - left < (since < TimeSpan.FromDays(3) ? 0.3 : 0.15)) return factor;
        var used = from - left < 0.01 ? 2 : Math.Clamp((from - there) / (from - left), 0.5, 2);
        // It may have run dry days ago, so empty never says it uses less.
        if (found == FoundLeft.Empty) used = Math.Max(used, 1);
        return Math.Clamp(factor * Math.Sqrt(used), LeastFactor, MostFactor);
    }

    private const double Grown = 1.05;

    /// <summary>What's growing against a lawn's use: little when nothing is, more as it grows. The thirstiest thing there counts.</summary>
    public static double Kc(IEnumerable<Crop> crops, DateOnly day) => crops.Where(c => c.Started <= day && (c.Finished is not { } over || day < over)).Select(c =>
    {
        if (c.Ready is not { } ready || ready <= c.Started) return Grown;
        var grown = (day.DayNumber - c.Started.DayNumber) / (double)(ready.DayNumber - c.Started.DayNumber);
        return grown <= 0.25 ? 0.7 : grown >= 0.5 ? Grown : 0.7 + (grown - 0.25) / 0.25 * 0.35;
    }).DefaultIfEmpty(0.3).Max();

    /// <summary>"about a third left".</summary>
    public static string About(double left) => left switch
    {
        <= 0 => "probably empty", < 0.12 => "nearly empty", < 0.29 => "about a quarter left", < 0.42 => "about a third left", < 0.58 => "about half left", < 0.71 => "about two thirds left", < 0.88 => "about three quarters left", _ => "about full",
    };

    /// <summary>The three coolest months there. The tropics have none worth saving water in.</summary>
    public static bool IsCool(int month, double latitude) => latitude < -23.5 ? month is 6 or 7 or 8 : latitude > 23.5 && month is (12 or 1 or 2);

    /// <summary>What else is worth saying of it, a sentence each.</summary>
    public static IEnumerable<string> Says(Level level, DateOnly today, bool hasFloat = false)
    {
        ArgumentNullException.ThrowIfNull(level);
        if (level.Hot is { } hot) yield return hot <= today ? "It's a hot day: fill it now." : $"Hot days coming: fill it before {(hot == today.AddDays(1) ? "tomorrow" : hot.ToString("dddd", Here))}.";
        if (level.RainFilled is { } rain && level.Left > 0.5) yield return $"{Whose(rain, today)} rain probably filled it.";
        if (level.Drenched is not null) yield return "After that much rain, check the overflow is running clear.";
        if (level.RainToday) yield return "Today's rain isn't counted until tomorrow.";
        if (level.Assumed) yield return "Counted as planted: say what's in it.";
        if (level.NoWeather)
        {
            yield return "An estimate, and an early one: there's no weather to go by, so every day counts as hot and dry.";
            yield break;
        }

        if (level.RainUnknown) yield return "Rain isn't counted: your weather doesn't have any in it.";
        yield return $"{(level.Rough ? "A rougher estimate, from the temperature alone" : "An estimate")}: it learns each time you {(hasFloat ? "say what the float shows" : "fill it")}.";
    }

    private static readonly CultureInfo Here = CultureInfo.GetCultureInfo("en-AU");
    private static string Whose(DateOnly day, DateOnly today) => (today.DayNumber - day.DayNumber) switch { 0 => "Today's", 1 => "Yesterday's", < 7 => day.ToString("dddd", Here) + "'s", _ => $"The {day.ToString("d MMMM", Here)}" };
    private static DateOnly Later(DateOnly a, DateOnly b) => a > b ? a : b;
}
