using System.Globalization;
using Potager.Contracts.Garden.V1;

namespace Potager.Rules;

/// <param name="Bed">Where, when it has a bed.</param>
public sealed record InTheCold(string Plant, Guid? Bed, Frost Frost, Start Start, DateOnly StartedOn);

/// <summary>A night, by the day it begins on, and what frost would harm.</summary>
public sealed record FrostNight(DateOnly Night, double Coldest, IReadOnlyList<string> Cover, IReadOnlyList<string> Trays, IReadOnlyCollection<Guid> Beds);

public static class FrostWatch
{
    /// <summary>From one evening to the next morning.</summary>
    private static readonly TimeOnly Dusk = new(18, 0), Morning = new(10, 0);

    private static readonly CultureInfo Here = CultureInfo.GetCultureInfo("en-AU");

    /// <summary>The night there is something to do about: until morning it's still last evening's.</summary>
    public static DateOnly NightOf(DateTimeOffset now, TimeZoneInfo zone) => TimeZoneInfo.ConvertTime(now, zone).DateTime is var wall && TimeOnly.FromDateTime(wall) < Morning ? DateOnly.FromDateTime(wall).AddDays(-1) : DateOnly.FromDateTime(wall);

    /// <summary>The coldest it's forecast to be that night, by its hours, or by the day after's coldest for want of them. Null when it isn't known.</summary>
    public static double? Coldest(HomeWeather home, DateOnly night, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(home);
        var (from, to) = (GardenClock.At(night, Dusk, zone), GardenClock.At(night.AddDays(1), Morning, zone));
        return home.Hours.Where(h => h.At >= from && h.At <= to).Min(h => h.TemperatureC) ?? home.Days.FirstOrDefault(d => d.Day == night.AddDays(1))?.MinC;
    }

    /// <summary>Null when there's nothing to save. What was sown in a tray lately is taken to be in it still, where it can be carried in. Of what nobody has said how it takes frost, nothing's said.</summary>
    /// <param name="trayDays">How long seedlings stay in trays.</param>
    /// <param name="hard">Hard enough to harm what takes a light one.</param>
    public static FrostNight? At(DateOnly night, double coldest, IEnumerable<InTheCold> growing, int trayDays, bool hard = false)
    {
        var all = growing.ToLookup(p => p.Start == Start.Tray && p.StartedOn.AddDays(trayDays) > night);
        List<InTheCold> trays = [.. all[true].Where(p => p.Frost is Frost.Tender or Frost.Light)], cover = [.. all[false].Where(p => p.Frost == Frost.Tender || (hard && p.Frost == Frost.Light))];
        static List<string> Names(IEnumerable<InTheCold> of) => [.. of.Select(p => JobRules.Name(p.Plant)).Distinct().Order(StringComparer.Ordinal)];
        return cover.Count + trays.Count == 0 ? null : new(night, coldest, Names(cover), Names(trays), [.. cover.Concat(trays).Select(p => p.Bed).OfType<Guid>().Distinct()]);
    }

    public static string Title(FrostNight frost, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(frost);
        var when = (frost.Night.DayNumber - today.DayNumber) switch { < 0 => "this morning", 0 => "tonight", 1 => "tomorrow night", _ => $"on {frost.Night.ToString("dddd", Here)} night" };
        return $"Frost's likely {when} (about {PlantingAdvice.Degrees(frost.Coldest)})";
    }

    public static string Detail(FrostNight frost)
    {
        ArgumentNullException.ThrowIfNull(frost);
        var (cover, trays) = (Some(frost.Cover), Some(frost.Trays));
        return cover.Length == 0 ? $"Bring in the trays of {trays}." : trays.Length == 0 ? $"Cover the {cover}." : $"Cover the {cover}, and bring in the trays of {trays}.";
    }

    /// <summary>A notice has two lines.</summary>
    private static string Some(IReadOnlyList<string> names) => names.Count <= 4 ? JobRules.List(names) : $"{string.Join(", ", names.Take(3))} and {names.Count - 3} others";
}
