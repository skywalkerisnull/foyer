using System.Globalization;
using Feeding.Contracts.V1;
using Foyer;

namespace Feeding.Module.Web;

/// <summary>
/// What a page asks Lumen about, as it's written in an address: "timeline.30d.2", "chart-sleep.2026-12-01_2026-12-14". Where from, over what, and whose when there are several. Everything Lumen or the
/// person is told of it is made here from those: nothing in the address is repeated.
/// </summary>
public sealed record LumenAbout(string Place, LumenRange Range, DateOnly? From = null, DateOnly? To = null, int? Baby = null)
{
    /// <summary>One of the conversations with the Lumen Feeding had, to go on from: "talk.12.2".</summary>
    public int? Talk { get; private init; }
    public static string Before(int talk, int? baby) => $"talk.{talk}{(baby is { } b ? "." + b : "")}";

    private const string Iso = "yyyy-MM-dd", Chart = "chart-";
    private static readonly IReadOnlyDictionary<string, string> Places = new Dictionary<string, string> { ["today"] = "Today", ["timeline"] = "Timeline", ["solids"] = "Solids", ["records"] = "Records" };
    private static readonly IReadOnlyDictionary<string, LumenRange> Ranges = new Dictionary<string, LumenRange>
    {
        ["24h"] = LumenRange.Unspecified, ["today"] = LumenRange.Today, ["7d"] = LumenRange.Week, ["30d"] = LumenRange.Month, ["90d"] = LumenRange.ThreeMonths, ["all"] = LumenRange.All,
    };

    public string ChartName => Place.StartsWith(Chart, StringComparison.Ordinal) ? Place[Chart.Length..] : "";
    public string Label => ChartName is { Length: > 0 } chart ? $"{ChartAt.All.First(c => c.Name == chart).Title} chart" : Places[Place];

    /// <summary>By what a page calls itself: "Timeline", or a chart's title and "chart", with whatever comes after.</summary>
    public static LumenAbout Of(string label, LumenRange range, DateOnly? from, DateOnly? to, int? baby)
    {
        var chart = ChartAt.All.FirstOrDefault(c => label.StartsWith(c.Title + " chart", StringComparison.Ordinal)).Name;
        return new(chart is not null ? Chart + chart : Places.FirstOrDefault(p => p.Value == label).Key ?? "records", range, from, to ?? from, baby);
    }

    public override string ToString() => $"{Place}.{(From is { } from ? from == To ? Day(from) : $"{Day(from)}_{Day(To!.Value)}" : Ranges.First(r => r.Value == Range).Key)}{(Baby is { } baby ? "." + baby.ToString(CultureInfo.InvariantCulture) : "")}";

    /// <summary>Null for anything a page of ours wouldn't write.</summary>
    public static LumenAbout? Read(string code)
    {
        if (code.Split('.') is not [var place, var over, .. var rest] || rest.Length > 1) return null;
        if (place != "talk" && !Places.ContainsKey(place) && !(place.StartsWith(Chart, StringComparison.Ordinal) && ChartAt.All.Any(c => c.Name == place[Chart.Length..]))) return null;
        int? baby = null;
        if (rest is [var whose])
        {
            if (!int.TryParse(whose, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id == 0) return null;
            baby = id;
        }

        if (place == "talk") return int.TryParse(over, NumberStyles.None, CultureInfo.InvariantCulture, out var talk) ? new("records", default, Baby: baby) { Talk = talk } : null;
        if (Ranges.TryGetValue(over, out var range)) return new(place, range, Baby: baby);
        var days = over.Split('_').Select(d => DateOnly.TryParseExact(d, Iso, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : (DateOnly?)null).ToList();
        return days.Count is 1 or 2 && days[0] is { } from && days[^1] is { } to && to >= from ? new(place, default, from, to, baby) : null;
    }

    public LumenSubject Subject => new() { Range = Range, Day = From is { } from ? Day(from) : "", Until = To is { } to && to != From ? Day(to) : "", Label = Label, Chart = Place == "solids" ? Place : ChartName };

    /// <summary>What someone would mostly ask of it. A page may have its own.</summary>
    public string Question(string range) => Over(range.StartsWith("last ", StringComparison.Ordinal) ? "the " + range : range);

    private string Over(string range) => ChartName is { Length: > 0 } chart ? $"What does the {ChartAt.All.First(c => c.Name == chart).Title.ToLowerInvariant()} chart show over {range}?" : $"Summarise {range}.";

    private static string Day(DateOnly day) => day.ToString(Iso, CultureInfo.InvariantCulture);
}
