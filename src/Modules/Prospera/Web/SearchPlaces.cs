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
        [ProsperaAddress.Home] = "overview dashboard summary net worth",
        ["/prospera/week"] = "budget envelopes spend spending safe month",
        ["/prospera/accounts"] = "balances banks debts assets",
        ["/prospera/transactions"] = "spending payments history statement",
        ["/prospera/flow"] = "where does my pay go holding accounts salary route sankey",
        ["/prospera/goals"] = "goal target saving",
        ["/prospera/recurring"] = "bill pay salary due subscriptions repeating",
        ["/prospera/settle"] = "shared spending owe owes owed household card pay back split who paid",
        ["/prospera/transfers"] = "move money between accounts",
        ["/prospera/import"] = "upload csv ofx qif bank file statement nabtrade shares report",
        ["/prospera/bank-feeds"] = "bank feed connect banksync redbark automatic fetch sync open banking import",
        ["/prospera/loans"] = "loan mortgage debt repayments interest paid off payoff",
        ["/prospera/shares"] = "share stocks stock ticker etf etfs portfolio holdings holding investments dividends",
        ["/prospera/reconcile"] = "reconciliation check balance statement match",
        ["/prospera/forecast"] = "future projection warnings paid off payoff retire retirement tax super",
        ["/prospera/whatif"] = "scenario scenarios compare",
        ["/prospera/categories"] = "category rule",
        ["/prospera/people"] = "person household",
        ["/prospera/changes"] = "audit record who changed",
        ["/prospera/export"] = "excel download spreadsheet backup",
    };

    /// <summary>Things to do, and pages the navigation doesn't list.</summary>
    private static readonly SearchPlace[] Actions =
    [
        new("Add account", "/prospera/accounts", "/prospera/accounts", "plus", "new account create open bank card"),
        new("Add a loan", "/prospera/loans/new", "/prospera/loans/new", "plus", "new loan mortgage home car borrow"),
        new("Add a transaction", "/prospera/transactions/add", "/prospera/transactions/add", "plus", "new transaction spent record enter"),
        new("Add a bill", "/prospera/recurring/add?kind=bill", "/prospera/recurring/add", "plus", "new bill regular payment subscription"),
        new("Add income", "/prospera/recurring/add?kind=income", "/prospera/recurring/add", "plus", "new pay salary wages"),
        new("Add a goal", "/prospera/goals/add", "/prospera/goals", "plus", "new goal target save"),
        new("Add a buy", "/prospera/shares/add?kind=buy", "/prospera/shares/add", "plus", "buy bought purchase shares stocks etf"),
        new("Record a dividend", "/prospera/shares/add?kind=dividend", "/prospera/shares/add", "plus", "dividend dividends distribution shares stocks etf franking"),
        new("Share prices", "/prospera/shares/prices", "/prospera/shares/prices", "shares", "price prices paste update stocks etf ticker"),
        new("Reconcile", "/prospera/reconcile", "/prospera/reconcile", "check", "reconciliation check balance statement"),
        new("Import a file", "/prospera/import", "/prospera/import", "import", "upload csv ofx qif bank statement nabtrade shares report xls"),
        new("Remove an import", "/prospera/import", "/prospera/import", "import", "undo import delete bank file take out again"),
        new("Connect a bank", "/prospera/bank-feeds/add", "/prospera/bank-feeds/add", "plus", "bank feed connection banksync redbark key automatic sync"),
        new("New what if", "/prospera/whatif/new", "/prospera/whatif/new", "branch", "scenario add create compare"),
        new("Forecast events", "/prospera/forecast/events", "/prospera/forecast/events", "ahead", "when paid off payoff ends warnings timeline"),
        new("Forecast assumptions", "/prospera/forecast/assumptions", "/prospera/forecast/assumptions", "ahead", "inflation interest rate tax growth"),
        new("The day budget weeks start on", "/prospera/week/starts", "/prospera/week/starts", "calendar", "week starts monday sunday first day of the week"),
        new("Budget settings", "/prospera/week/settings", "/prospera/week/settings", "week", "start week accounts in the budget"),
        new("Category rules", CategoryForms.Rules, "/prospera/categories", "rule", "automatic categorise"),
        new("Export", "/prospera/export", "/prospera/export", "export", "excel download spreadsheet backup"),
        new("Start again", StartAgainForms.Page, StartAgainForms.Page, "history", "clear reset wipe erase put back restore"),
        new("Your profile", "/prospera/profile", "/prospera/profile", "people", "account settings name assistant"),
    ];

    /// <summary>Every place there is now: the navigation's pages, then the things to do that don't repeat one.</summary>
    public static IReadOnlyList<SearchPlace> All { get; } =
    [
        .. AppPages.Links.Where(l => l.Href != SearchEndpoints.Page).Select(l => new SearchPlace(l.Label, l.Href, l.Href, l.Icon, PageWords.GetValueOrDefault(l.Href, ""))),
        .. Actions.Where(a => AppPages.Exists(a.Page) && !AppPages.Links.Any(l => l.Href == a.Href && l.Label == a.Label)),
    ];

    /// <summary>Those that match, the best first, and the best's rank; 3 when none does.</summary>
    public static (IReadOnlyList<SearchPlace> Places, int Total, int Rank) Find(string text, int most, bool mayChange = true)
    {
        var search = SearchTerms.Parse(text);
        var found = All.Where(p => mayChange || !AppPages.Changes(p.Href.Split('?', '#')[0])).Select((place, order) => (place, order, rank: search.Rank(place.Label, [], place.Words)))
            .Where(x => x.rank is not null)
            .OrderBy(x => x.rank).ThenBy(x => x.order)
            .ToList();
        return ([.. found.Take(most).Select(x => x.place)], found.Count, found.Count == 0 ? SearchTerms.Anywhere : found[0].rank!.Value);
    }
}
