using Foyer;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;

namespace Feeding.Module.Web;

/// <summary>The page someone is on, for another child. What's shown goes along (how many days, which kinds); what's one child's, or was chosen, typed or just done, doesn't.</summary>
internal static class SamePage
{
    /// <summary>Named one by one, so that something new in an address stays behind until someone has thought about it.</summary>
    private static string[] Goes(string path) => path switch
    {
        "/feeding/timeline" => ["from", "day", "days", "view", "kind", "deleted"],
        "/feeding/foods" => ["view", "show", "type", "kind", "every", "sort", "deleted", "open"],
        _ when path.StartsWith("/feeding/foods/", StringComparison.Ordinal) || path.StartsWith("/feeding/meals/", StringComparison.Ordinal) => ["list"],
        "/feeding/events" => ["category"],
        "/feeding/observations" => ["kind"],
        "/feeding/medicines" => ["deleted"],
        _ when path.StartsWith("/feeding/charts/", StringComparison.Ordinal) => ["range", "view", "from", "to", "off"],
        _ => [],
    };

    /// <summary>The same, or today when what this page is of is off for them: they haven't got this one.</summary>
    public static string For(int baby, HttpContext here, Uses uses, string? list) =>
        here.GetEndpoint()?.Metadata is { } says && uses.Of(baby).OffIn(says, (here.Request.RouteValues["kind"] ?? here.Request.RouteValues["name"])?.ToString()) is not null
            ? For(baby, here.Request, "/feeding/today") : For(baby, here.Request, list);

    /// <summary>Where a page about one record goes for another child, for what's drawn round a page and isn't told by it.</summary>
    public static string? ListFor(HttpRequest here) => here.Path.Value?.Split('/') switch
    {
        ["", "feeding", "timeline", _, ..] => "/feeding/timeline" + here.QueryString.Value,
        ["", "feeding", "lumen", var id, ..] when int.TryParse(id, out _) => "/feeding/lumen",
        _ => null,
    };

    /// <param name="list">Where to instead, from a page about one child's record: the other hasn't got that one.</param>
    public static string For(int baby, HttpRequest here, string? list)
    {
        var (path, query) = list is null ? (here.Path.Value!, here.QueryString.Value ?? "") : list.Split('?', 2) is [var before, var after] ? (before, after) : (list, "");
        var goes = Goes(path);
        var kept = QueryHelpers.ParseQuery(query).Where(q => goes.Contains(q.Key, StringComparer.OrdinalIgnoreCase)).SelectMany(q => q.Value.Select(v => KeyValuePair.Create(q.Key, v)));
        return path + QueryString.Create(kept.Append(new(CurrentBaby.Field, baby.ToString(System.Globalization.CultureInfo.InvariantCulture))));
    }
}
