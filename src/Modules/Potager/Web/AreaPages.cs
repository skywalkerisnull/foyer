using Potager.Contracts.Garden.V1;

namespace Potager.Web;

/// <summary>Which area of the garden a page shows, and how to get to one. With only one, no address says so and nothing asks.</summary>
internal static class AreaPages
{
    private const string Cookie = "potager.area";

    /// <summary>The one that's asked for, or else the one last looked at, or else the first. Null when nobody has drawn one. A link to one that's gone shows another.</summary>
    public static Area? Shown(HttpContext http, IReadOnlyList<Area> areas, string? asked)
    {
        Area? Find(string? id) => areas.FirstOrDefault(a => a.Id == id);
        return Find(asked) ?? Find(http.Request.Cookies[Cookie]) ?? areas.FirstOrDefault();
    }

    /// <summary>Opened again next time. Not when the phone is only fetching the page to keep (js/sw.js).</summary>
    public static void Remember(HttpContext http, string? id, DateTimeOffset now)
    {
        if (id is null || http.Request.Cookies[Cookie] == id || (http.Request.Headers["Sec-Fetch-Dest"] == "empty" && !http.Request.Headers.ContainsKey("HX-Request"))) return;
        http.Response.Cookies.Append(Cookie, id, new() { Expires = now.AddDays(365), SameSite = SameSiteMode.Lax, HttpOnly = true, Secure = http.Request.IsHttps, IsEssential = true });
    }

    public static string View(Area area, bool several) => several ? "/potager/garden/" + area.Id : "/potager/garden";

    /// <summary>Where a bed is shown among the others.</summary>
    public static string Line(Bed bed) => $"/potager/garden{(bed.AreaName.Length > 0 ? "/" + bed.Placement.AreaId : "")}#bed-{bed.Id}";

    /// <param name="area">Null with only one.</param>
    /// <param name="also">"bed=…", "add=pot".</param>
    public static string Edit(string? area, string also = "") => "/potager/garden/edit" + (string.Join('&', new[] { area is null ? "" : "area=" + area, also }.Where(t => t.Length > 0)) is { Length: > 0 } query ? "?" + query : "");
}
