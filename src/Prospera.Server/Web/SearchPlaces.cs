using Prospera.Server.Search;

namespace Prospera.Server.Web;

/// <summary>A page to go to, or something to do, that a search can find.</summary>
/// <param name="Label">What it is called.</param>
/// <param name="Href">Where it leads.</param>
/// <param name="Page">The <c>@page</c> address it needs: it is only offered once that page exists.</param>
/// <param name="Icon">From IconSprite.</param>
/// <param name="Words">Other words people might type for it.</param>
internal sealed record SearchPlace(string Label, string Href, string Page, string Icon, string Words = "");

/// <summary>Places and things to do, found beside the household's own records.</summary>
internal static class SearchPlaces
{
    /// <summary>Other words for the pages in <see cref="AppPages"/>, by address.</summary>
    private static readonly Dictionary<string, string> PageWords = new()
    {
        ["/"] = "overview dashboard summary net worth",
        ["/week"] = "budget envelopes spend spending safe month",
        ["/accounts"] = "balances banks debts assets",
        ["/transactions"] = "spending payments history statement",
        ["/flow"] = "where does my pay go holding accounts salary route sankey",
        ["/goals"] = "goal target saving",
        ["/recurring"] = "bill pay salary due subscriptions repeating",
        ["/settle"] = "shared spending owe owes owed household card pay back split who paid",
        ["/transfers"] = "move money between accounts",
        ["/import"] = "upload csv ofx qif bank file statement",
        ["/loans"] = "loan mortgage debt repayments interest paid off payoff",
        ["/shares"] = "share stocks stock ticker etf etfs portfolio holdings holding investments dividends",
        ["/reconcile"] = "reconciliation check balance statement match",
        ["/forecast"] = "future projection warnings paid off payoff retire retirement tax super",
        ["/whatif"] = "scenario scenarios compare",
        ["/categories"] = "category rule",
        ["/people"] = "person household",
        ["/changes"] = "audit record who changed",
        ["/export"] = "excel download spreadsheet backup",
    };

    /// <summary>Things to do, and pages the navigation doesn't list.</summary>
    private static readonly SearchPlace[] Actions =
    [
        new("Add account", "/accounts", "/accounts", "plus", "new account create open bank card"),
        new("Add a loan", "/loans/new", "/loans/new", "plus", "new loan mortgage home car borrow"),
        new("Add a transaction", "/transactions/add", "/transactions/add", "plus", "new transaction spent record enter"),
        new("Add a bill", "/recurring/add?kind=bill", "/recurring/add", "plus", "new bill regular payment subscription"),
        new("Add income", "/recurring/add?kind=income", "/recurring/add", "plus", "new pay salary wages"),
        new("Add a goal", "/goals/add", "/goals", "plus", "new goal target save"),
        new("Add a buy", "/shares/add?kind=buy", "/shares/add", "plus", "buy bought purchase shares stocks etf"),
        new("Record a dividend", "/shares/add?kind=dividend", "/shares/add", "plus", "dividend dividends distribution shares stocks etf franking"),
        new("Share prices", "/shares/prices", "/shares/prices", "shares", "price prices paste update stocks etf ticker"),
        new("Reconcile", "/reconcile", "/reconcile", "check", "reconciliation check balance statement"),
        new("Import a file", "/import", "/import", "import", "upload csv ofx qif bank statement"),
        new("Remove an import", "/import", "/import", "import", "undo import delete bank file take out again"),
        new("New what if", "/whatif/new", "/whatif/new", "branch", "scenario add create compare"),
        new("Forecast events", "/forecast/events", "/forecast/events", "ahead", "when paid off payoff ends warnings timeline"),
        new("Forecast assumptions", "/forecast/assumptions", "/forecast/assumptions", "ahead", "inflation interest rate tax growth"),
        new("Budget settings", "/week/settings", "/week/settings", "week", "start week accounts in the budget"),
        new("Category rules", CategoryForms.Rules, "/categories", "rule", "automatic categorise"),
        new("Export", "/export", "/export", "export", "excel download spreadsheet backup"),
        new("Theme", "/profile#theme", "/profile", "people", "dark light appearance colours mode"),
        new("Your profile and sign out", "/profile", "/profile", "people", "log out logout signout account settings name"),
    ];

    /// <summary>Every place there is now: the navigation's pages, then the things to do that don't repeat one.</summary>
    public static IReadOnlyList<SearchPlace> All { get; } =
    [
        .. AppPages.Links.Select(l => new SearchPlace(l.Label, l.Href, l.Href, l.Icon, PageWords.GetValueOrDefault(l.Href, ""))),
        .. Actions.Where(a => AppPages.Exists(a.Page) && !AppPages.Links.Any(l => l.Href == a.Href && l.Label == a.Label)),
    ];

    /// <summary>Those that match, the best first, and the best's rank; 3 when none does.</summary>
    public static (IReadOnlyList<SearchPlace> Places, int Total, int Rank) Find(string text, int most)
    {
        var search = SearchTerms.Parse(text);
        var found = All.Select((place, order) => (place, order, rank: search.Rank(place.Label, [], place.Words)))
            .Where(x => x.rank is not null)
            .OrderBy(x => x.rank).ThenBy(x => x.order)
            .ToList();
        return ([.. found.Take(most).Select(x => x.place)], found.Count, found.Count == 0 ? SearchTerms.Anywhere : found[0].rank!.Value);
    }
}
