using System.Security.Claims;
using Mise.Server.Auth;
using Mise.Server.Web.Components.Ui;

namespace Mise.Server.Web;

/// <summary>One place in the app's navigation. <paramref name="Covers"/> are the path prefixes that make it active.</summary>
public sealed record NavItem(string Text, string Href, IconName Icon, string[] Covers);

/// <summary>
/// The app's navigation: the desktop sidebar, the phone tab bar and the More page. Lists only the pages that exist;
/// products and roast guides are for parents (the server still checks every action).
/// </summary>
public static class AppNav
{
    private static readonly NavItem Plan = new("Plan", "/mise/plan", IconName.Calendar, ["/mise/plan"]);
    private static readonly NavItem Recipes = new("Recipes", "/mise/recipes", IconName.Book, ["/mise/recipes", "/mise/meals"]);
    private static readonly NavItem WhatCanWeMake = new("What can we make", "/mise/what-can-we-make", IconName.Search, ["/mise/what-can-we-make"]);
    private static readonly NavItem Cook = new("Cook", "/mise/cook", IconName.Flame, ["/mise/cook"]);
    private static readonly NavItem Shopping = new("Shopping", "/mise/shopping", IconName.Cart, ["/mise/shopping"]);
    private static readonly NavItem Pantry = new("Pantry", "/mise/pantry", IconName.Pantry, ["/mise/pantry"]);
    private static readonly NavItem Products = new("Products", "/mise/products", IconName.Link, ["/mise/products"]);
    private static readonly NavItem Freezer = new("Freezer", "/mise/freezer", IconName.Freezer, ["/mise/freezer"]);
    private static readonly NavItem Takeaway = new("Takeaway places", "/mise/takeaway", IconName.Takeaway, ["/mise/takeaway"]);
    private static readonly NavItem People = new("People", "/mise/people", IconName.People, ["/mise/people"]);
    private static readonly NavItem RoastGuides = new("Roast guides", "/mise/roasts", IconName.Timer, ["/mise/roasts"]);

    private static readonly NavItem[] ParentSidebar =
    [
        Plan, Recipes, WhatCanWeMake, Cook, Shopping, Pantry, Products, Freezer, Takeaway, People, RoastGuides,
    ];

    private static readonly NavItem[] ChildSidebar = [.. ParentSidebar.Where(i => i != RoastGuides && i != Products)];

    private static readonly NavItem[] TabItems =
    [
        Plan,
        // On phone "What can we make?" sits under Recipes (flow-sitemap); on desktop it has its own sidebar item.
        Recipes with { Covers = ["/mise/recipes", "/mise/meals", "/mise/what-can-we-make"] },
        Cook,
        Shopping,
        new("More", "/mise/more", IconName.Menu, ["/mise/more", "/mise/more", "/mise/notifications", "/mise/pantry", "/mise/products", "/mise/freezer", "/mise/takeaway", "/mise/people", "/mise/roasts"]),
    ];

    private static readonly NavItem[] ParentMore = [Pantry, Products, Freezer, Takeaway, People, RoastGuides];
    private static readonly NavItem[] ChildMore = [Pantry, Freezer, Takeaway, People];

    public static IReadOnlyList<NavItem> Sidebar(bool isParent) => isParent ? ParentSidebar : ChildSidebar;

    public static IReadOnlyList<NavItem> Tabs => TabItems;

    /// <summary>Each place's own colour, in the sidebar, the phone's tab bar and on the More page. Recipes, the freezer and takeaway have their meals' colour.</summary>
    public static string? Tone(NavItem item) => item.Href switch
    {
        "/mise/plan" => "k-plan",
        "/mise/recipes" => "k-recipe",
        "/mise/what-can-we-make" => "k-find",
        "/mise/cook" => "k-cook",
        "/mise/shopping" => "k-shopping",
        "/mise/pantry" => "k-pantry",
        "/mise/products" => "k-products",
        "/mise/freezer" => "k-freezer",
        "/mise/takeaway" => "k-takeaway",
        "/mise/people" => "k-people",
        "/mise/roasts" => "k-roasts",
        "/mise/more" => "k-more",
        _ => null,
    };

    public static IReadOnlyList<NavItem> More(bool isParent) => isParent ? ParentMore : ChildMore;

    /// <summary>
    /// Whether <paramref name="path"/> ("/" + the base-relative path, no query or fragment) is within the item:
    /// equal to one of its Covers entries or below it, whole segments only.
    /// </summary>
    public static bool IsActive(NavItem item, string path)
    {
        foreach (var prefix in item.Covers)
        {
            if (string.Equals(path, prefix, StringComparison.OrdinalIgnoreCase)
                || path.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>Who is signed in, as far as the app chrome cares. Authorisation itself stays with the policies.</summary>
public static class SignedIn
{
    /// <summary>A parent or a child of the household (the fallback policy's test).</summary>
    public static bool IsMember(ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true
        && (user.HasClaim(MiseRoles.ClaimType, MiseRoles.Parent) || user.HasClaim(MiseRoles.ClaimType, MiseRoles.Child));

    public static bool IsParent(ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true && user.HasClaim(MiseRoles.ClaimType, MiseRoles.Parent);

    /// <summary>The display name, or "You".</summary>
    public static string Name(ClaimsPrincipal user) =>
        string.IsNullOrWhiteSpace(user.Identity?.Name) ? "You" : user.Identity.Name;
}
