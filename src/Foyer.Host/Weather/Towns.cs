using System.Globalization;

namespace Foyer.Host.Weather;

internal sealed record KnownTown(string Id, string Name, string State, short LatitudeTenths, short LongitudeTenths, short ElevationM)
{
    /// <summary>The clock people there go by: the state's, but for the one town that keeps South Australia's.</summary>
    public string Zone => (State, Name) switch
    {
        ("New South Wales", "Broken Hill") => "Australia/Broken_Hill",
        ("New South Wales" or "Australian Capital Territory", _) => "Australia/Sydney",
        ("Victoria", _) => "Australia/Melbourne",
        ("Queensland", _) => "Australia/Brisbane",
        ("South Australia", _) => "Australia/Adelaide",
        ("Northern Territory", _) => "Australia/Darwin",
        ("Tasmania", _) => "Australia/Hobart",
        ("Western Australia", _) => "Australia/Perth",
        _ => throw new InvalidOperationException($"Nobody has said which clock {State} goes by."),
    };
}

/// <summary>Australian towns, the biggest first, from GeoNames (CC BY 4.0) by tools/towns. In the program, so nobody outside is told what's looked for.</summary>
internal static class Towns
{
    public const int Most = 10, Fewest = 2;

    private static readonly Lazy<IReadOnlyList<KnownTown>> All = new(() =>
    {
        using var lines = new StreamReader(typeof(Towns).Assembly.GetManifestResourceStream("towns.tsv")!);
        return [.. lines.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split('\t')).Select(t => new KnownTown(t[0], t[1], t[2], Number(t[3]), Number(t[4]), Number(t[5])))];
    });

    /// <param name="first">The zones whose towns come before the others, so that a bigger one elsewhere doesn't take their place in the ten.</param>
    public static IEnumerable<KnownTown> Starting(string with, Func<string, bool>? first = null)
    {
        var found = All.Value.Where(t => t.Name.StartsWith(with, StringComparison.OrdinalIgnoreCase));
        if (first is null) return found.Take(Most);
        var all = found.ToList();
        var zones = all.Select(t => t.Zone).Distinct().Where(first).ToHashSet();
        return all.OrderBy(t => !zones.Contains(t.Zone)).Take(Most);
    }

    public static KnownTown? Find(string id) => All.Value.FirstOrDefault(t => t.Id == id);

    private static short Number(string text) => short.Parse(text, CultureInfo.InvariantCulture);
}
