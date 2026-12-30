using System.Globalization;
using Feeding.Contracts.V1;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;

namespace Feeding.Module.Web;

/// <summary>What the foods page shows. It's all in the address, so a reload, Back or a shared link shows the same.</summary>
/// <param name="Show">One of <see cref="Shows"/>.</param>
/// <param name="Kinds">Any of these. None is every kind.</param>
/// <param name="Every">Only what's meant to be given at least this often, in days.</param>
/// <param name="Open">What's chosen in the drawing, by its key, or nothing.</param>
/// <param name="Sort">The list's column, with "-" before it for the other way up.</param>
public sealed record FoodsAt(string View, string Show, string Type, IReadOnlyList<int> Kinds, int? Every, string Sort, bool Deleted, string Open = "")
{
    public static readonly IReadOnlyList<(string Id, string Name)> Views = [("cards", "Cards"), ("list", "List"), ("from", "Made from")];
    public static readonly IReadOnlyList<(string Id, string Name)> Types = [("", "Everything"), ("ingredient", "Ingredients"), ("food", "Foods"), ("meal", "Meals")];
    /// <summary>What's been reacted to is under that, and never among what's due or still to try.</summary>
    public static readonly IReadOnlyList<(string Id, string Name, Func<FoodItem, bool> Has)> Shows =
    [
        ("", "All", _ => true), ("allergens", "Allergens", i => i.Allergen), ("due", "Due", i => i.Due), ("never", "Not had yet", i => i.State == FoodState.NotYet && !i.Named),
        ("had", "Had", i => i.Had.Length > 0), ("reacted", "Reaction", i => i.State == FoodState.Reacted),
    ];
    private static readonly string[] Columns = ["name", "state", "last", "times"];

    /// <summary>What it opens as, for whoever is asking. That's said by saying nothing.</summary>
    private (string View, string Sort) Opens { get; init; } = (Views[0].Id, Columns[0]);

    /// <summary>Anything may be missing or nonsense: then it's as if it weren't said.</summary>
    public static FoodsAt Of(IQueryCollection query, Ways ways) => Of(query, (ways.Mine(FeedingSettings.FoodsView), ways.Mine(FeedingSettings.FoodsSort)));

    /// <summary>The list a food's or a meal's own page was opened from, which its address says: read as the list's own address is, so it can only lead there.</summary>
    public static FoodsAt From(IQueryCollection query, Ways ways) => Of(new QueryCollection(QueryHelpers.ParseQuery(query["list"])), ways);

    /// <summary>To a food's or a meal's page, or what's pressed on it, with the way back to what's shown here.</summary>
    public string To(string path) => Query() is { Length: > 0 } shown ? QueryHelpers.AddQueryString(path, "list", shown[1..]) : path;

    private static FoodsAt Of(IQueryCollection query, (string View, string Sort) opens) => new(
        Views.Any(v => v.Id == query["view"]) ? query["view"].ToString() : opens.View,
        Shows.Any(s => s.Id == query["show"]) ? query["show"].ToString() : "",
        Types.Any(t => t.Id == query["type"]) ? query["type"].ToString() : "",
        [.. query["kind"].Select(Number).OfType<int>().Distinct().Order()],
        Number(query["every"]), Columns.Any(c => query["sort"] == c || query["sort"] == "-" + c) ? query["sort"].ToString() : opens.Sort, query["deleted"] == "true",
        query["view"] == "from" && query["open"].ToString().Split('-') is [("food" or "meal") and var kind, var id] && Number(id) is { } open ? $"{kind}-{open}" : "") { Opens = opens };

    private static int? Number(string? sent) => int.TryParse(sent, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : null;

    /// <summary>How many of the filter's own boxes are in use.</summary>
    public int Filters => (Type.Length > 0 ? 1 : 0) + (Kinds.Count > 0 ? 1 : 0) + (Every is null ? 0 : 1);

    /// <summary>But for <see cref="Show"/>, whose choices are counted out of these.</summary>
    public bool Fits(FoodItem i) =>
        (Type switch { "meal" => i.Meal is not null, "ingredient" => i.Meal is null && i.Tier == FoodTier.Ingredient, "food" => i.Meal is null && i.Tier != FoodTier.Ingredient, _ => true })
        && (Kinds.Count == 0 || i.Kinds.Any(Kinds.Contains)) && (Every is null || i.Every is > 0 && i.Every <= Every);

    public bool Has(FoodItem i) => Fits(i) && Shows.First(s => s.Id == Show).Has(i);

    public IEnumerable<FoodItem> Sorted(IEnumerable<FoodItem> items)
    {
        var named = items.OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase);
        return Sort switch
        {
            "-name" => named.Reverse(), "state" => named.OrderBy(i => i.Urgency), "-state" => named.OrderByDescending(i => i.Urgency),
            "last" => named.OrderBy(i => i.Last, StringComparer.Ordinal), "-last" => named.OrderByDescending(i => i.Last, StringComparer.Ordinal),
            "times" => named.OrderBy(i => i.Times), "-times" => named.OrderByDescending(i => i.Times), _ => named,
        };
    }

    /// <summary>Pressing a column again turns it over. Dates and figures begin with the most.</summary>
    public FoodsAt By(string column) => this with { Sort = column is "last" or "times" ? Sort == "-" + column ? column : "-" + column : Sort == column ? "-" + column : column };

    /// <param name="done">What was just done here, to be said once.</param>
    public string Url(string done = "") => "/feeding/foods" + Query(done);

    public string Query(string done = "")
    {
        List<string> query = [];
        if (View != Opens.View) query.Add($"view={View}");
        if (Show.Length > 0) query.Add($"show={Show}");
        if (Type.Length > 0) query.Add($"type={Type}");
        query.AddRange(Kinds.Select(k => $"kind={k}"));
        if (Every is { } days) query.Add($"every={days}");
        if (Sort != Opens.Sort) query.Add($"sort={Sort}");
        if (Deleted) query.Add("deleted=true");
        if (Open.Length > 0 && View == "from") query.Add($"open={Open}");
        if (done.Length > 0) query.Add($"done={done}");
        return query.Count > 0 ? "?" + string.Join('&', query) : "";
    }
}
