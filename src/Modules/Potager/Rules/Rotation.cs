using System.Globalization;
using Potager.Contracts.Garden.V1;

namespace Potager.Rules;

/// <summary>Something that grew in a bed and is finished.</summary>
/// <param name="Area">Null when nobody said whereabouts.</param>
public sealed record Grown(Family Family, string Plant, DateOnly From, DateOnly To, Plot? Area);

/// <summary>The same family in the same soil again brings back its pests and diseases. It's only ever said, and never refuses.</summary>
public static class Rotation
{
    public const int Years = 3;
    /// <summary>What was out again sooner than this, in days, never took.</summary>
    private const int Took = 30;

    private static bool Matters(Family family) => family is Family.Tomato or Family.Cabbage or Family.Pea or Family.Onion or Family.Carrot or Family.Beet or Family.Pumpkin;

    /// <summary>A pot's soil is changed, and a tree stays.</summary>
    public static bool In(BedKind bed) => bed is not (BedKind.Pot or BedKind.Tree);

    /// <summary>"Tomato family"; empty when nobody has said.</summary>
    public static string Name(Family family) => family switch
    {
        Family.Unspecified => "", Family.Pumpkin => "Pumpkin and cucumber family", Family.Grass => "Grasses, like corn", Family.MorningGlory => "Morning glory family", Family.Other => "Another family", _ => family + " family",
    };

    /// <summary>The last of its family to be out of the same place, too lately, by the time this goes in.</summary>
    public static Grown? Before(Family family, DateOnly start, Plot? area, IEnumerable<Grown> there) => !Matters(family) ? null
        : there.Where(g => g.Family == family && g.To <= start && start < Clear(g) && g.To >= g.From.AddDays(Took) && (area is not { } here || g.Area is not { } its || here.Overlaps(its))).MaxBy(g => g.To);

    /// <summary>The last of each family that isn't clear yet, anywhere in the bed.</summary>
    public static IEnumerable<Grown> Waiting(DateOnly today, IEnumerable<Grown> there)
    {
        Grown[] all = [.. there];
        return all.Select(g => g.Family).Distinct().Order().Select(f => Before(f, today, null, all)).OfType<Grown>();
    }

    public static DateOnly Clear(Grown was) => was.To.AddYears(Years);

    public static string Says(Grown was) => $"{Name(was.Family)} was here until {Month(was.To)} ({JobRules.Name(was.Plant)}). Best to wait until {Month(Clear(was))}, or use another bed.";

    public static string Month(DateOnly day) => day.ToString("MMMM yyyy", CultureInfo.GetCultureInfo("en-AU"));
}
