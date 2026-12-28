namespace Prospera.Server.Web;

/// <summary>What the accounts are listed by.</summary>
internal enum AccountGrouping
{
    Kind,
    Bank,
    Type,
    Owe,
    Goals,
}

/// <summary>
/// The accounts page's address. Its grouping is in the address, or else the one last chosen in this browser, which a cookie keeps, or else what they or the home
/// chose (<see cref="ProsperaSettings.AccountsBy"/>).
/// Only choosing one changes the cookie: opening a page never does.
/// </summary>
/// <param name="Person">Only this person's accounts.</param>
/// <param name="Show">"assets" or "debts", or null for both.</param>
/// <param name="By">What the accounts are listed by.</param>
/// <param name="SaysBy">Whether the address says so even for the usual one.</param>
internal sealed record AccountsAddress(string? Person, string? Show, AccountGrouping By, bool SaysBy)
{
    public const string CookieName = "prospera.accounts-by";

    /// <summary>The choices in the order shown, with what each means.</summary>
    public static readonly IReadOnlyList<(AccountGrouping By, string Label, string Hint)> Choices =
    [
        (AccountGrouping.Kind, "Kind", "Everyday, super, property, debts"),
        (AccountGrouping.Bank, "Bank", "Everything at each bank or fund"),
        (AccountGrouping.Type, "Type", "Savings, credit card, mortgage and so on"),
        (AccountGrouping.Owe, "Own or owe", "What you own, then what you owe"),
        (AccountGrouping.Goals, "Goals", "Behind, on track or reached"),
    ];

    public static AccountsAddress Of(HttpContext context, ISettings settings)
    {
        var request = context.Request;
        var said = Parse(request.Query["by"]);
        return new(Text(request.Query["person"]), request.Query["show"].ToString() is "assets" or "debts" ? request.Query["show"].ToString() : null,
            said ?? Parse(settings.Get(ProsperaSettings.AccountsBy, context))!.Value, said is not null);
    }

    public static string Key(AccountGrouping by) => by switch
    {
        AccountGrouping.Bank => "bank",
        AccountGrouping.Type => "type",
        AccountGrouping.Owe => "owe",
        AccountGrouping.Goals => "goals",
        _ => "kind",
    };

    /// <summary>Null for anything that isn't one of <see cref="Choices"/>.</summary>
    public static AccountGrouping? Parse(string? key) => Choices.Where(c => Key(c.By) == key).Select(c => (AccountGrouping?)c.By).FirstOrDefault();

    /// <summary>Remembers the choice in this browser, unless it is what it would be without.</summary>
    public static void Save(HttpContext context, ISettings settings, AccountGrouping by)
    {
        var options = new CookieOptions { MaxAge = TimeSpan.FromDays(365), HttpOnly = true, SameSite = SameSiteMode.Lax, Secure = context.Request.IsHttps, IsEssential = true };
        if (Key(by) != settings.Get(ProsperaSettings.AccountsBy, Whom.Person(context.User))) context.Response.Cookies.Append(CookieName, Key(by), options);
        else context.Response.Cookies.Delete(CookieName, options);
    }

    public string Link(bool closed = false)
    {
        var query = string.Join('&', new[]
        {
            Person is null ? null : $"person={Uri.EscapeDataString(Person)}", Show is null ? null : $"show={Show}", closed ? "closed=true" : null,
            SaysBy || By != AccountGrouping.Kind ? $"by={Key(By)}" : null,
        }.OfType<string>());
        return query.Length == 0 ? "/prospera/accounts" : "/prospera/accounts?" + query;
    }

    private static string? Text(string? value) => string.IsNullOrEmpty(value) ? null : value;
}
