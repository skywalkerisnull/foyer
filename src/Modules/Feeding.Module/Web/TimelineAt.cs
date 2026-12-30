using System.Globalization;
using System.Text.RegularExpressions;
using Feeding.Contracts.V1;
using Microsoft.AspNetCore.Http;

namespace Feeding.Module.Web;

/// <summary>What the timeline shows. It's all in the address, so a reload, Back or a shared link shows the same.</summary>
/// <param name="From">The first day, where someone chose one. Otherwise it's <paramref name="Days"/> up to <paramref name="Day"/>.</param>
/// <param name="Kinds">Only these. Empty is every kind, and 0 alone is none of them.</param>
/// <param name="Baby">Whose, when there are several: another tab may be about another child.</param>
public sealed partial record TimelineAt(DateOnly? From, DateOnly? Day, int Days, string View, IReadOnlyList<int> Kinds, bool Deleted, int? Baby)
{
    /// <summary>How many days it opens on, for whoever is asking. That's said by saying nothing.</summary>
    private int Opens { get; init; } = Stretches[0];
    /// <summary>The most that can be shown at once.</summary>
    public int Most { get; private init; } = FeedingSettings.TimelineLongest.Of(FeedingSettings.TimelineLongest.Usual);

    /// <summary>The page an entry was opened from, when that isn't the timeline: "sleep", or "observations.weight" for one kind of them.</summary>
    public string? Back { get; private init; }

    /// <summary>To an entry, from a page other than the timeline.</summary>
    public static TimelineAt FromPage(string page, int? baby) => new(null, null, Stretches[0], "ribbon", [], false, baby) { Back = page };

    public static readonly IReadOnlyList<(string Id, string Name)> Views = [("list", "List"), ("ribbon", "Ribbon"), ("lanes", "Lanes")];
    private static readonly IReadOnlyList<int> Stretches = [.. FeedingSettings.TimelineDays.Choices!.Select(c => int.Parse(c.Value, CultureInfo.InvariantCulture))];
    public static int Shortest => Stretches[0];
    /// <summary>Those there's room for.</summary>
    public IReadOnlyList<int> Offered => [.. Stretches.Where(d => d <= Most)];

    /// <summary>Anything may be missing or nonsense: then it's as if it weren't said.</summary>
    public static TimelineAt Of(IQueryCollection query, Ways ways)
    {
        var most = ways.Get(FeedingSettings.TimelineLongest);
        var opens = Math.Min(int.Parse(ways.Mine(FeedingSettings.TimelineDays), CultureInfo.InvariantCulture), Stretches.Last(d => d <= most));
        return new(
            Date(query["from"]), Date(query["day"]),
            int.TryParse(query["days"], NumberStyles.None, CultureInfo.InvariantCulture, out var days) && days <= most && Stretches.Contains(days) ? days : opens,
            Views.Any(v => v.Id == query["view"]) ? query["view"].ToString() : ways.Mine(FeedingSettings.TimelineView),
            KindsOf(query["kind"]),
            query["deleted"] == "true",
            int.TryParse(query[CurrentBaby.Field], NumberStyles.None, CultureInfo.InvariantCulture, out var baby) ? baby : null) { Back = Backs().IsMatch(query["back"].ToString()) ? query["back"].ToString() : null, Opens = opens, Most = most };
    }

    /// <summary>The form always sends a 0, as ticks taken off aren't sent: with nothing else it's none, and not everything.</summary>
    private static IReadOnlyList<int> KindsOf(IEnumerable<string?> sent)
    {
        List<int> kinds = [.. sent.Select(k => int.TryParse(k, NumberStyles.None, CultureInfo.InvariantCulture, out var kind) && System.Enum.IsDefined((EntryKind)kind) ? kind : -1).Where(k => k >= 0).Distinct().Order()];
        if (kinds is [0]) return None;
        kinds.Remove(0);
        return kinds.Count == Marks.Kinds.Count ? [] : kinds;
    }

    public static readonly IReadOnlyList<int> None = [0];
    public bool ShowsNone => Kinds is [0];

    [GeneratedRegex(@"^(today|sleep|solids|medicines|events(\.[1-9])?|observations(\.[a-z]{1,20})?)\z")]
    private static partial Regex Backs();

    private static DateOnly? Date(string? sent) => DateOnly.TryParseExact(sent, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) && d.Year is >= 2001 and < 9998 ? d : null;

    /// <summary>The first and last days shown: never past today, nor more than can be shown at once.</summary>
    public (DateOnly First, DateOnly Last) Shown(DateOnly today)
    {
        var last = Day is { } day && day < today ? day : today;
        if (From is not { } first) return (last.AddDays(1 - Days), last);
        if (first > last) (first, last) = (last, first < today ? first : today);
        return (last.DayNumber - first.DayNumber < Most ? first : last.AddDays(1 - Most), last);
    }

    /// <summary>With a day in it, for the way back from an entry: as it is when it's shown already, so that what was being looked at stays. A day that isn't shown is gone to.</summary>
    public TimelineAt With(DateOnly day, DateOnly today) => Day is null && Shown(today) is var (first, last) && (day < first || day > last) ? this with { Day = day } : this;

    public bool Has(EntryKind kind) => Kinds.Count == 0 || Kinds.Contains((int)kind);

    /// <summary>To the timeline, or to one entry of it that leads back.</summary>
    public string Url(string path = "/feeding/timeline", string? done = null)
    {
        if (Back is not null)
        {
            var (page, only) = Back.Split('.') is [var p, var o] ? (p, $"{(p == "events" ? "category" : "kind")}={o}") : (Back, "");
            var said = done is null ? "" : $"done={done}";
            var whose = Baby is { } whom ? $"{CurrentBaby.Field}={whom}" : "";
            return path == "/feeding/timeline" ? Joined($"/feeding/{page}", only, whose, said) : Joined(path, $"back={Back}", whose, said);
        }

        List<string> query = [];
        if (From is { } from) query.Add($"from={from:yyyy-MM-dd}");
        if (Day is { } day) query.Add($"day={day:yyyy-MM-dd}");
        if (From is null && Days != Opens) query.Add($"days={Days}");
        query.Add($"view={View}");
        query.AddRange(Kinds.Select(k => $"kind={k}"));
        if (Deleted) query.Add("deleted=true");
        if (Baby is { } baby) query.Add($"{CurrentBaby.Field}={baby}");
        if (done is not null) query.Add($"done={done}");
        return path + "?" + string.Join('&', query);
    }

    private static string Joined(string path, params string[] query) => string.Join('&', query.Where(q => q.Length > 0)) is { Length: > 0 } said ? $"{path}?{said}" : path;
}
