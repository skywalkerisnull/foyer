using System.Globalization;
using Potager.Contracts.Garden.V1;

namespace Potager.Rules;

/// <param name="Days">The soonest it's ready, from being started.</param>
public sealed record ToPlant(SowingWindow? Window, Frost Frost, Start Start, int? Days = null, int? MinSoilC = null);

/// <summary>What the weather says of planting. What isn't known isn't there, and the lines that need it are left out.</summary>
/// <param name="FirstFrost">The usual ones, by month and day.</param>
/// <param name="Nights">The coldest forecast for each day that's looked ahead to.</param>
/// <param name="SoilC">About what it is now, 6 cm down.</param>
/// <param name="FrostBelowC">The forecast that's likely to mean frost in this garden.</param>
public sealed record PlantingWeather(DateOnly? FirstFrost, DateOnly? LastFrost, IReadOnlyList<(DateOnly Day, double MinC)> Nights, double? SoilC, int FrostBelowC)
{
    public static PlantingWeather None { get; } = new(null, null, [], null, PlantingAdvice.FrostBelow);
}

public sealed record Advised(Advice Advice, string Why, DateOnly? OpensOn = null);

/// <summary>Whether to start something now, soon or later, from its months, the usual frosts and the forecast.</summary>
public static class PlantingAdvice
{
    /// <summary>A frosty night, as the Bureau's frost maps count them, unless the home says its garden is colder or warmer than the forecast.</summary>
    public const int FrostBelow = 2;
    /// <summary>A hard frost is this much colder again: 0 degrees.</summary>
    public const int Harder = 2;

    private static readonly CultureInfo Here = CultureInfo.GetCultureInfo("en-AU");

    /// <summary>Null when its months aren't known: there's no advice to give.</summary>
    /// <param name="soon">How many days ahead is soon.</param>
    /// <param name="lastWeeks">How many days from the end are its last weeks.</param>
    public static Advised? For(ToPlant plant, PlantingWeather weather, DateOnly today, int soon, int lastWeeks = SowingWindow.LastWeeks)
    {
        ArgumentNullException.ThrowIfNull(plant);
        ArgumentNullException.ThrowIfNull(weather);
        if (plant.Window is not { } window) return null;
        if (window.Opens(today) is { } opens) return new(opens.DayNumber - today.DayNumber <= soon ? Advice.Soon : Advice.Wait, $"From {Date(opens)}", opens);
        var tray = plant.Start == Start.Tray;
        if (plant.Frost == Frost.Tender)
        {
            if (Season(weather) is { } frosts)
            {
                var (first, last) = frosts;
                var inside = Within(today, first, last);
                // Early in the frosts there's no knowing: what's in a tray would outgrow it by the end of them.
                if (!inside && plant.Days is { } days && Next(first, today) is var frost && today.AddDays(days) > frost)
                    return new(Advice.Wait, $"Too late this season: it needs {days} days, and frost usually comes about {Date(frost)}.");
                if (inside) return tray ? new(Advice.NowUnderCover, $"Start it in a tray under cover, and plant out after about {Date(last)}, when frost usually ends.") : new(Advice.Wait, $"Frost usually ends here about {Date(last)}.");
            }

            if (Colder(weather, weather.FrostBelowC, below: true) is { } night)
                return tray ? new(Advice.NowUnderCover, $"Start it in a tray under cover: {Night("frost", night, today)}.") : new(Advice.Wait, $"{Night("Frost", night, today)}.");
        }
        else if (plant.Frost == Frost.Light && !tray && Colder(weather, weather.FrostBelowC - Harder, below: false) is { } hard) return new(Advice.Wait, $"{Night("A hard frost", hard, today)}.");

        if (plant is { Start: Start.Direct, MinSoilC: { } least } && weather.SoilC is { } soil && soil < least) return new(Advice.Wait, $"The soil's about {Degrees(soil)}, and it wants {least}°.");
        return new(Advice.Now, window.Around(today) is { } open ? $"{(window.IsLastWeeks(today, lastWeeks) ? "Last weeks: until" : "Until")} {Date(open.Last)}" : "All year");
    }

    private static (DateOnly First, DateOnly Last)? Season(PlantingWeather weather) => (weather.FirstFrost, weather.LastFrost) is ({ } first, { } last) ? (first, last) : null;

    /// <summary>By month and day, over the new year when it goes that way.</summary>
    private static bool Within(DateOnly today, DateOnly first, DateOnly last)
    {
        static int Of(DateOnly day) => day.Month * 100 + day.Day;
        var (now, from, to) = (Of(today), Of(first), Of(last));
        return from <= to ? now >= from && now <= to : now >= from || now <= to;
    }

    /// <summary>The next time that day of the year comes round, after today.</summary>
    private static DateOnly Next(DateOnly day, DateOnly today)
    {
        DateOnly In(int year) => new(year, day.Month, Math.Min(day.Day, DateTime.DaysInMonth(year, day.Month)));
        return In(today.Year) is var this_ && this_ > today ? this_ : In(today.Year + 1);
    }

    private static (DateOnly Day, double MinC)? Colder(PlantingWeather weather, int than, bool below) => weather.Nights.Where(n => below ? n.MinC < than : n.MinC <= than).OrderBy(n => n.Day).Select(n => ((DateOnly, double)?)n).FirstOrDefault();

    private static string Night(string what, (DateOnly Day, double MinC) night, DateOnly today) => $"{what}'s likely {(night.Day == today.AddDays(1) ? "tomorrow" : "on " + night.Day.ToString("dddd", Here))} (about {Degrees(night.MinC)})";

    internal static string Degrees(double c) => string.Create(CultureInfo.InvariantCulture, $"{Math.Round(c, MidpointRounding.AwayFromZero) + 0.0:0}°").Replace('-', '−');
    private static string Date(DateOnly day) => day.ToString("d MMMM", Here);
}

/// <summary>What's sown a little at a time comes round again.</summary>
public static class Succession
{
    /// <summary>After this many turns gone by, it's no longer the next of a run.</summary>
    private const int Missed = 3;

    /// <summary>How many days ago the last lot went in, and since when it's been time for the next; null when it isn't. Its months have to be open, and the last lot sown in this run of them.</summary>
    /// <param name="ticked">The last day someone said not now.</param>
    public static (int Ago, DateOnly From)? Due(SowingWindow? window, int? every, DateOnly? last, DateOnly? ticked, DateOnly today)
    {
        if (window is not { } w || !w.Has(today.Month) || every is not { } days || last is not { } sown) return null;
        if (w.Around(today) is { } open && sown < open.First) return null;
        if (today > sown.AddDays(days * (1 + Missed))) return null;
        var from = (ticked > sown ? ticked.Value : sown).AddDays(days);
        return today >= from ? (today.DayNumber - sown.DayNumber, from) : null;
    }

    public static string Says(int ago) => $"Sow again: the last lot went in {(ago == 1 ? "yesterday" : $"{ago} days ago")}";
}
