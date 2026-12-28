using System.Globalization;
using Feeding.Contracts.V1;
using Microsoft.AspNetCore.Http;

namespace Feeding.Module.Web;

/// <summary>What the timeline shows. It's all in the address, so a reload, Back or a shared link shows the same.</summary>
/// <param name="From">The first day, where someone chose one. Otherwise it's <paramref name="Days"/> up to <paramref name="Day"/>.</param>
/// <param name="Kinds">Only these. None is every kind.</param>
/// <param name="Baby">Whose, when there are several: another tab may be about another child.</param>
public sealed record TimelineAt(DateOnly? From, DateOnly? Day, int Days, string View, IReadOnlyList<int> Kinds, bool Deleted, int? Baby)
{
    private const int Most = 90;
    public static readonly IReadOnlyList<(string Id, string Name)> Views = [("list", "List"), ("ribbon", "Ribbon"), ("lanes", "Lanes")];
    public static readonly IReadOnlyList<int> Stretches = [7, 30, Most];

    /// <summary>Anything may be missing or nonsense: then it's as if it weren't said.</summary>
    public static TimelineAt Of(IQueryCollection query) => new(
        Date(query["from"]), Date(query["day"]),
        int.TryParse(query["days"], NumberStyles.None, CultureInfo.InvariantCulture, out var days) && Stretches.Contains(days) ? days : Stretches[0],
        Views.Any(v => v.Id == query["view"]) ? query["view"].ToString() : "ribbon",
        [.. query["kind"].Select(k => int.TryParse(k, NumberStyles.None, CultureInfo.InvariantCulture, out var kind) && kind > 0 && System.Enum.IsDefined((EntryKind)kind) ? kind : 0).Where(k => k > 0).Distinct().Order()],
        query["deleted"] == "true",
        int.TryParse(query[CurrentBaby.Field], NumberStyles.None, CultureInfo.InvariantCulture, out var baby) ? baby : null);

    private static DateOnly? Date(string? sent) => DateOnly.TryParseExact(sent, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) && d.Year is >= 2001 and < 9998 ? d : null;

    /// <summary>The first and last days shown: never past today, nor more than can be shown at once.</summary>
    public (DateOnly First, DateOnly Last) Shown(DateOnly today)
    {
        var last = Day is { } day && day < today ? day : today;
        if (From is not { } first) return (last.AddDays(1 - Days), last);
        if (first > last) (first, last) = (last, first < today ? first : today);
        return (last.DayNumber - first.DayNumber < Most ? first : last.AddDays(1 - Most), last);
    }

    public bool Has(EntryKind kind) => Kinds.Count == 0 || Kinds.Contains((int)kind);

    /// <summary>To the timeline, or to one entry of it that leads back.</summary>
    public string Url(string path = "/feeding/timeline", string? done = null)
    {
        List<string> query = [];
        if (From is { } from) query.Add($"from={from:yyyy-MM-dd}");
        if (Day is { } day) query.Add($"day={day:yyyy-MM-dd}");
        if (From is null && Days != Stretches[0]) query.Add($"days={Days}");
        query.Add($"view={View}");
        query.AddRange(Kinds.Select(k => $"kind={k}"));
        if (Deleted) query.Add("deleted=true");
        if (Baby is { } baby) query.Add($"{CurrentBaby.Field}={baby}");
        if (done is not null) query.Add($"done={done}");
        return path + "?" + string.Join('&', query);
    }
}
