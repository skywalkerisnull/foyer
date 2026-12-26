using System.Reflection;
using Microsoft.AspNetCore.Components;

namespace Prospera.Server.Web;

/// <summary>Where a link sits: always in view, in the rail but under "More" on a phone, or in the "Looking ahead" or "Set up" group.</summary>
internal enum NavPlace
{
    Main,
    MoreOnPhone,
    LookingAhead,
    SetUp,
}

internal sealed record MenuLink(string Href, string Label, string Icon, NavPlace Place = NavPlace.Main);

/// <summary>The pages there are, and the navigation to them.</summary>
internal static class AppPages
{
    /// <summary>
    /// The navigation, in order: one line for each link. A link shows once a page with that <c>@page</c> address exists.
    /// </summary>
    private static readonly MenuLink[] All =
    [
        new("/", "Overview", "home"),
        new("/week", "This week", "week"),
        new("/accounts", "Accounts", "accounts"),
        new("/transactions", "Transactions", "list"),
        new("/flow", "Money flow", "flow", NavPlace.MoreOnPhone),
        new("/goals", "Goals", "flag", NavPlace.MoreOnPhone),
        new("/loans", "Loans", "loan", NavPlace.MoreOnPhone),
        new("/shares", "Shares", "shares", NavPlace.MoreOnPhone),
        new("/recurring", "Bills and income", "repeat", NavPlace.MoreOnPhone),
        new("/settle", "Settling up", "people", NavPlace.MoreOnPhone),
        new("/transfers", "Transfers", "transfer", NavPlace.MoreOnPhone),
        new("/reconcile", "Reconcile", "check", NavPlace.MoreOnPhone),
        new("/import", "Import", "import", NavPlace.MoreOnPhone),
        new("/forecast", "Forecast", "ahead", NavPlace.LookingAhead),
        new("/whatif", "What if", "branch", NavPlace.LookingAhead),
        new("/categories", "Categories", "tag", NavPlace.SetUp),
        new("/people", "People", "people", NavPlace.SetUp),
        new("/changes", "Changes", "history", NavPlace.SetUp),
        new("/export", "Export", "export", NavPlace.SetUp),
    ];

    private static readonly HashSet<string> Routes =
        [.. typeof(AppPages).Assembly.GetTypes().SelectMany(t => t.GetCustomAttributes<RouteAttribute>()).Select(r => r.Template)];

    public static readonly IReadOnlyList<MenuLink> Links = [.. All.Where(l => Exists(l.Href))];

    /// <summary>Whether a page has exactly this <c>@page</c> address, such as "/accounts/{id}".</summary>
    public static bool Exists(string template) => Routes.Contains(template);

    /// <summary>Whether a link leads to the page shown, or to one it belongs to: /accounts for /accounts/123.</summary>
    public static bool IsCurrent(MenuLink link, PathString path) =>
        link.Href == "/" ? path == "/" : path.StartsWithSegments(link.Href);
}
