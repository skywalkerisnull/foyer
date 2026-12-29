using System.Reflection;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Routing.Template;

namespace Prospera.Server.Web;

/// <param name="Href">The page's address.</param>
/// <param name="Label">What it is called.</param>
/// <param name="Icon">From IconSprite.</param>
/// <param name="Tab">Its tab's word, when that is shorter than the page's name.</param>
internal sealed record MenuLink(string Href, string Label, string Icon, string? Tab = null);

/// <summary>One of the five places in the menu, with the pages that are its tabs.</summary>
/// <param name="Href">Where it opens.</param>
/// <param name="Label">What the menu calls it.</param>
/// <param name="Icon">From IconSprite.</param>
/// <param name="Links">Its pages in order. A single one shows no tabs.</param>
/// <param name="Ahead">js/pages.js fetches it before it is asked for. Not for one that works out a forecast.</param>
/// <param name="Also">Other addresses that belong to it.</param>
internal sealed record AppArea(string Href, string Label, string Icon, IReadOnlyList<MenuLink> Links, bool Ahead = false, params string[] Also)
{
    /// <summary>Whether the page shown is one of its, or belongs to one: /recurring and /week/settings are Budget's.</summary>
    public bool Has(PathString path) => Links.Any(l => AppPages.IsCurrent(l, path)) || Also.Any(a => path.StartsWithSegments(a));
}

/// <summary>The pages there are, and the menu to them.</summary>
internal static class AppPages
{
    /// <summary>The menu, in order. A tab shows once a page with that <c>@page</c> address exists.</summary>
    public static readonly IReadOnlyList<AppArea> Areas = AreasThere(
    [
        new(ProsperaAddress.Home, "Home", "home", [new(ProsperaAddress.Home, "Home", "home", "Overview"), new(SearchEndpoints.Page, "Search", "search")], Ahead: true, "/prospera/net-worth", "/prospera/in-and-out", "/prospera/attention"),
        new("/prospera/week", "Budget", "budget",
        [
            new("/prospera/week", "This week", "budget"),
            new("/prospera/recurring", "Bills and income", "repeat"),
            new("/prospera/settle", "Settling up", "people"),
        ], Ahead: true),
        new("/prospera/accounts", "Accounts", "accounts",
        [
            new("/prospera/accounts", "Accounts", "accounts", "All"),
            new("/prospera/loans", "Loans", "loan"),
            new("/prospera/shares", "Shares", "shares"),
            new("/prospera/reconcile", "Reconcile", "check"),
        ], Ahead: true),
        new("/prospera/goals", "Plan", "plan",
        [
            new("/prospera/goals", "Goals", "flag"),
            new("/prospera/forecast", "Forecast", "ahead"),
            new("/prospera/whatif", "What if", "branch"),
        ]),
        new("/prospera/transactions", "Activity", "activity",
        [
            new("/prospera/transactions", "Transactions", "list"),
            new("/prospera/transfers", "Transfers", "transfer"),
            new("/prospera/flow", "Money flow", "flow"),
            new("/prospera/import", "Import", "import"),
            new("/prospera/bank-feeds", "Bank feeds", "repeat"),
        ], Ahead: true),
    ]);

    /// <summary>What is seldom changed: beside Overview, and listed on /profile.</summary>
    public static readonly IReadOnlyList<MenuLink> SetUp = There(
    [
        new("/prospera/profile", "Your profile", "gear"),
        new("/prospera/categories", "Categories and rules", "tag"),
        new("/prospera/people", "People", "people"),
        new("/prospera/export", "Export", "export"),
        new("/prospera/changes", "Changes", "history"),
    ]);

    /// <summary>Every page of the menu.</summary>
    public static readonly IReadOnlyList<MenuLink> Links = [.. Areas.SelectMany(a => a.Links), .. SetUp];

    private static HashSet<string>? routes;
    private static List<(TemplateMatcher Matcher, Type? Page)>? matchers;

    private static IEnumerable<Type> Pages => typeof(AppPages).Assembly.GetTypes().Where(t => t.GetCustomAttributes<RouteAttribute>().Any());

    /// <summary>Whether a page has exactly this <c>@page</c> address, such as "/prospera/accounts/{id}".</summary>
    public static bool Exists(string template) => (routes ??= [.. Pages.SelectMany(t => t.GetCustomAttributes<RouteAttribute>()).Select(r => r.Template)]).Contains(template);

    /// <summary>Whether a page has this address, whatever its parameters have to be.</summary>
    public static bool AnyAt(string pattern) => Exists(pattern) || routes!.Any(r => FormPage.IsSame(r, pattern));

    /// <summary>Whether a link leads to the page shown, or to one it belongs to: /accounts for /accounts/123.</summary>
    public static bool IsCurrent(MenuLink link, PathString path) =>
        path.StartsWithSegments(link.Href);

    /// <summary>The area of the page shown. Null for what is seldom changed.</summary>
    public static AppArea? AreaOf(PathString path) => Areas.FirstOrDefault(a => a.Has(path));

    /// <summary>Whether the page at this address is only for changing records.</summary>
    public static bool Changes(string path) => At(path)?.GetCustomAttributes<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>().Any(a => a.Policy == Auth.ProsperaPolicies.Change) == true;

    /// <summary>How the page at this address opens over another, or null when it is only ever a page.</summary>
    public static PanelAttribute? PanelAt(string path) => At(path)?.GetCustomAttribute<PanelAttribute>();

    private static Type? At(string path) =>
        (matchers ??= [.. Pages.SelectMany(t => t.GetCustomAttributes<RouteAttribute>().Select(r => (Template: TemplateParser.Parse(r.Template.TrimStart('/')), Page: t)))
            .OrderBy(p => RoutePrecedence.ComputeInbound(p.Template)).Select(p => (new TemplateMatcher(p.Template, []), p.Page))])
        .FirstOrDefault(m => m.Matcher.TryMatch(path, [])).Page;

    private static AppArea[] AreasThere(AppArea[] areas) => [.. areas.Select(a => a with { Links = There([.. a.Links]) }).Where(a => a.Links.Count > 0)];

    private static MenuLink[] There(MenuLink[] links) => [.. links.Where(l => Exists(l.Href))];
}
