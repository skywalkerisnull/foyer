using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

/// <summary>The forms of /categories, which has the rules too, as a view of their own.</summary>
internal static class CategoryForms
{
    private const string Page = "/prospera/categories";
    /// <summary>The page's other view.</summary>
    public const string Rules = Page + "?view=rules";

    public static void MapCategoryForms(this IEndpointRouteBuilder app)
    {
        app.MapForm("/prospera/categories/add", Page, ([FromForm] string? name, [FromForm] string? group, [FromForm] string? kind, HttpContext context, ProsperaApiClient api, CancellationToken ct) =>
            BackAsync(context, false, api.CreateCategoryAsync(new() { Name = name ?? "", Group = group ?? "", Kind = KindOf(kind) }, ct)));

        app.MapForm("/prospera/categories/{id}/edit", Page, (string id, [FromForm] uint version, [FromForm] string? name, [FromForm] string? group, [FromForm] string? kind, HttpContext context, ProsperaApiClient api, CancellationToken ct) =>
            BackAsync(context, false, api.UpdateCategoryAsync(new() { Id = id, Version = version, Name = name ?? "", Group = group ?? "", Kind = KindOf(kind) }, ct)));

        app.MapForm("/prospera/categories/{id}/archive", Page, (string id, [FromForm] uint version, HttpContext context, ProsperaApiClient api, CancellationToken ct) =>
            BackAsync(context, false, api.ArchiveCategoryAsync(new() { Id = id, Version = version }, ct)));

        app.MapForm("/prospera/categories/{id}/restore", Page, (string id, [FromForm] uint version, HttpContext context, ProsperaApiClient api, CancellationToken ct) =>
            BackAsync(context, false, api.RestoreCategoryAsync(new() { Id = id, Version = version }, ct)));

        app.MapForm("/prospera/categories/{id}/delete", Page, (string id, HttpContext context, ProsperaApiClient api, CancellationToken ct) => BackAsync(context, false, api.DeleteCategoryAsync(id, ct)));

        app.MapForm("/prospera/rules/add", Page, ([FromForm] string? text, [FromForm(Name = "account_id")] string? accountId, [FromForm(Name = "category_id")] string? categoryId, [FromForm(Name = "for_budget_id")] string? budgetId, [FromForm(Name = "money_back")] string? back, HttpContext context, ProsperaApiClient api, CancellationToken ct) =>
            BackAsync(context, true, api.CreateRuleAsync(new() { Text = text ?? "", AccountId = accountId ?? "", CategoryId = categoryId ?? "", ForBudgetId = budgetId ?? "", MoneyBack = MoneyBackText.Of(back) }, ct)));

        app.MapForm("/prospera/rules/{id}/edit", Page, (string id, [FromForm] uint version, [FromForm] string? text, [FromForm(Name = "account_id")] string? accountId, [FromForm(Name = "category_id")] string? categoryId, [FromForm(Name = "for_budget_id")] string? budgetId, [FromForm(Name = "money_back")] string? back,
            [FromForm] string? place, [FromForm(Name = "was_place")] string? was, HttpContext context, ProsperaApiClient api, CancellationToken ct) =>
            BackAsync(context, true, SaveAsync(api, new() { Id = id, Version = version, Text = text ?? "", AccountId = accountId ?? "", CategoryId = categoryId ?? "", ForBudgetId = budgetId ?? "", MoneyBack = MoneyBackText.Of(back) }, place?.Trim(), was, ct)));

        app.MapForm("/prospera/rules/{id}/move", Page, (string id, [FromForm] string? direction, HttpContext context, ProsperaApiClient api, CancellationToken ct) => BackAsync(context, true, MoveAsync(api, id, direction, ct)));

        app.MapForm("/prospera/rules/{id}/delete", Page, (string id, HttpContext context, ProsperaApiClient api, CancellationToken ct) => BackAsync(context, true, api.DeleteRuleAsync(id, ct)));

        app.MapForm("/prospera/rules/run", Page, async (ProsperaApiClient api, CancellationToken ct) =>
            Results.Redirect($"{Rules}&ran={(await api.ApplyRulesAsync(ct)).ToString(CultureInfo.InvariantCulture)}"));
    }

    /// <summary>What the rule says and, only when it was changed, its place among them, from 1.</summary>
    private static async Task SaveAsync(ProsperaApiClient api, UpdateRuleRequest rule, string? place, string? was, CancellationToken ct)
    {
        var isMoved = !string.IsNullOrEmpty(place) && place != was;
        var to = 0;
        if (isMoved)
        {
            var count = (await api.ListRulesAsync(ct)).Count;
            if (!int.TryParse(place, NumberStyles.None, CultureInfo.InvariantCulture, out to) || to < 1 || to > count)
            {
                var message = $"Enter a place from 1 to {count}.";
                throw new ApiValidationException(message, new Dictionary<string, string> { ["place"] = message });
            }
        }

        await api.UpdateRuleAsync(rule, ct);
        if (isMoved) await PlaceAsync(api, rule.Id, (_, _) => to - 1, ct);
    }

    /// <summary>To the top, or one place up or down from where the rule is now, whatever the page showed.</summary>
    private static Task MoveAsync(ProsperaApiClient api, string id, string? direction, CancellationToken ct) =>
        PlaceAsync(api, id, (from, last) => direction switch { "top" => 0, "up" => Math.Max(from - 1, 0), _ => Math.Min(from + 1, last) }, ct);

    /// <param name="to">Where it goes, from 0, given where it is and the last place.</param>
    private static async Task PlaceAsync(ProsperaApiClient api, string id, Func<int, int, int> to, CancellationToken ct)
    {
        var ids = (await api.ListRulesAsync(ct)).Select(r => r.Id).ToList();
        var from = ids.IndexOf(id);
        if (from < 0) throw new ApiNotFoundException();
        var place = Math.Min(to(from, ids.Count - 1), ids.Count - 1);
        if (place == from) return;
        ids.RemoveAt(from);
        await api.MoveRuleAsync(new() { Id = id, BeforeRuleId = place < ids.Count ? ids[place] : "" }, ct);
    }

    /// <summary>The page as it was, filter and all, without what it was told the last time.</summary>
    private static async Task<IResult> BackAsync(HttpContext context, bool isRule, Task done)
    {
        await done;
        // Kept as the browser wrote it: js/panel.js compares it with the address of the page under the panel.
        var query = (context.Request.QueryString.Value ?? "").TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).Where(q => !q.StartsWith("ran=", StringComparison.Ordinal)).ToList();
        if (isRule && !query.Contains("view=rules")) query.Insert(0, "view=rules");
        return Results.Redirect(LocalUrl.Safe(query.Count == 0 ? Page : $"{Page}?{string.Join('&', query)}"));
    }

    private static CategoryKind KindOf(string? kind) => kind switch
    {
        "income" => CategoryKind.Income,
        "spending" => CategoryKind.Spending,
        _ => CategoryKind.Unspecified,
    };
}
