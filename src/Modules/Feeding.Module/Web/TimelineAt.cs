using System.Globalization;
using Microsoft.AspNetCore.Http;

namespace Feeding.Module.Web;

/// <summary>What the timeline shows. It's all in the address, so a reload, Back or a shared link shows the same.</summary>
public sealed record TimelineAt(DateOnly? Day, string View, int Kind, bool Deleted)
{
    public static readonly IReadOnlyList<(string Id, string Name)> Views = [("list", "List"), ("ribbon", "Ribbon"), ("lanes", "Lanes")];

    /// <summary>Anything may be missing or nonsense: then it's as if it weren't said.</summary>
    public static TimelineAt From(IQueryCollection query) => From(query["day"], query["view"], query["kind"], query["deleted"]);

    private static TimelineAt From(string? day, string? view, string? kind, string? deleted) => new(
        DateOnly.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) && d.Year is >= 2001 and < 9998 ? d : null,
        Views.Any(v => v.Id == view) ? view! : "ribbon",
        int.TryParse(kind, NumberStyles.None, CultureInfo.InvariantCulture, out var k) && System.Enum.IsDefined((Contracts.V1.EntryKind)k) ? k : 0,
        deleted == "true");

    /// <summary>To the timeline, or to one entry of it that leads back.</summary>
    public string Url(string path = "/feeding/timeline", string? done = null)
    {
        List<string> query = [$"view={View}"];
        if (Day is { } day) query.Insert(0, $"day={day:yyyy-MM-dd}");
        if (Kind > 0) query.Add($"kind={Kind}");
        if (Deleted) query.Add("deleted=true");
        if (done is not null) query.Add($"done={done}");
        return path + "?" + string.Join('&', query);
    }
}
