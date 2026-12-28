using System.Globalization;
using Google.Type;
using Microsoft.AspNetCore.Http.Extensions;
using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

/// <summary>
/// Which transactions /transactions shows: its query, named after ListTransactionsRequest. <see cref="Url"/> writes only what is
/// set, so what a page was told once (what was just saved) isn't carried on.
/// </summary>
public sealed record TransactionFilter
{
    /// <summary>The category filter's choice for transactions that have none.</summary>
    public const string NoCategory = "none";

    public string PersonId { get; init; } = "";
    public string AccountId { get; init; } = "";
    public string CategoryId { get; init; } = "";
    public bool Uncategorised { get; init; }
    /// <summary>A date as typed, <c>2026-12-25</c>.</summary>
    public string From { get; init; } = "";
    public string To { get; init; } = "";
    public string Text { get; init; } = "";
    /// <summary>What was searched for on /search, when "See all" there led here.</summary>
    public string Search { get; init; } = "";
    public string PageToken { get; init; } = "";
    /// <summary>How many to show at once, up to <see cref="Most"/>; 0 for as many as the person chose (<see cref="ProsperaSettings.TransactionsShown"/>), which each "Show 50 more" adds.</summary>
    public int Show { get; init; }

    /// <summary>More than this on one page is slow to open on a phone: then it goes on to a next page.</summary>
    public const int Most = 300;

    /// <summary>Whether it leaves anything out. A later page of everything doesn't, nor does a longer one.</summary>
    public bool IsSet => this with { PageToken = "", Show = 0 } != new TransactionFilter();

    public static TransactionFilter Of(IQueryCollection query)
    {
        string Read(string name) => query[name].FirstOrDefault()?.Trim() ?? "";
        var category = Read("category_id");
        return new()
        {
            PersonId = Read("person_id"),
            AccountId = Read("account_id"),
            CategoryId = category == NoCategory ? "" : category,
            Uncategorised = category == NoCategory || Read("uncategorised") == "true",
            From = Read("from"),
            To = Read("to"),
            Text = Read("text"),
            Search = Read("search"),
            PageToken = Read("page_token"),
            Show = int.TryParse(Read("show"), NumberStyles.None, CultureInfo.InvariantCulture, out var show) ? Math.Min(show, Most) : 0,
        };
    }

    /// <summary>The page with these filters, and anything else to tell it once.</summary>
    public string Url(params IEnumerable<(string Name, string Value)> more)
    {
        IEnumerable<(string Name, string Value)> own =
        [
            ("person_id", PersonId), ("account_id", AccountId), ("category_id", Uncategorised ? NoCategory : CategoryId),
            ("from", From), ("to", To), ("text", Text), ("search", Search), ("page_token", PageToken),
            ("show", Show == 0 ? "" : Show.ToString(CultureInfo.InvariantCulture)),
        ];
        var query = new QueryBuilder(own.Concat(more).Where(p => p.Value.Length > 0).Select(p => KeyValuePair.Create(p.Name, p.Value)));
        return "/prospera/transactions" + query.ToQueryString();
    }

    /// <summary>How many it shows, for someone who is shown <paramref name="pageSize"/> at first.</summary>
    public int Rows(int pageSize) => Math.Clamp(Show, pageSize, Most);

    /// <summary>What it asks for, in words; empty when it isn't set.</summary>
    public string Words(HouseholdNames names)
    {
        var parts = new List<string>();
        if (Search.Length > 0) parts.Add($"a search for “{Search}”");
        if (Text.Length > 0) parts.Add($"“{Text}”");
        if (names.People.FirstOrDefault(p => p.Id == PersonId) is { } person) parts.Add(person.DisplayName);
        if (AccountId.Length > 0) parts.Add(names.AccountName(AccountId));
        if (Uncategorised) parts.Add("no category");
        if (names.Category(CategoryId) is { } category) parts.Add(category.Name);
        if (From.Length > 0) parts.Add("from " + Day(From));
        if (To.Length > 0) parts.Add("to " + Day(To));
        return string.Join(", ", parts);

        static string Day(string text) => DateOnly.TryParseExact(text, "yyyy-MM-dd", out var day) ? DayText.Short(day) : text;
    }

    /// <summary>Throws <see cref="ApiValidationException"/> when a date can't be read. What isn't asked for by the page itself takes the API's own number at a time.</summary>
    public ListTransactionsRequest ToRequest()
    {
        var typed = new TypedFields();
        var request = new ListTransactionsRequest
        {
            PersonId = PersonId, AccountId = AccountId, CategoryId = CategoryId, Uncategorised = Uncategorised, Text = Text, Search = Search, PageToken = PageToken,
            From = From.Length == 0 ? null : typed.Day("from", From),
            To = To.Length == 0 ? null : typed.Day("to", To),
        };
        typed.ThrowIfWrong();
        return request;
    }
}

/// <summary>Reads what was typed into dates and amounts, keeping what is wrong with each so a form shows all of it at once.</summary>
internal sealed class TypedFields
{
    private readonly Dictionary<string, string> errors = [];

    public void Wrong(string field, string message) => errors.TryAdd(field, message);

    /// <summary>A date from a date input.</summary>
    public Date? Day(string field, string? text)
    {
        if (DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
        {
            return new Date { Year = day.Year, Month = day.Month, Day = day.Day };
        }

        Wrong(field, string.IsNullOrWhiteSpace(text) ? "Enter a date." : "Enter a real date.");
        return null;
    }

    /// <summary>An amount above zero: which way it went is chosen, not typed. With <paramref name="orZero"/>, zero will do.</summary>
    public long PositiveCents(string field, string? text, bool orZero = false)
    {
        if (string.IsNullOrWhiteSpace(text)) Wrong(field, "Enter an amount.");
        else if (!MoneyText.TryParse(text, out var cents)) Wrong(field, "Enter an amount in dollars, such as 45.00.");
        else if (cents < 0 || (cents == 0 && !orZero)) Wrong(field, orZero ? "Enter an amount without a minus sign." : "Enter an amount above zero, without a minus sign.");
        else return cents;
        return 0;
    }

    /// <summary>The same, with the choice of money in or out giving its sign.</summary>
    public long FlowCents(string field, string? text, string directionField, string? direction)
    {
        var cents = PositiveCents(field, text);
        if (direction is "in") return cents;
        if (direction is not "out") Wrong(directionField, "Choose money in or money out.");
        return -cents;
    }

    public void ThrowIfWrong()
    {
        if (errors.Count > 0) throw new ApiValidationException("Something typed can't be read.", errors);
    }
}
