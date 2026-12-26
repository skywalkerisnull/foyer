using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

/// <summary>The forms of /categories, which has its rules too. The page has no filters to keep.</summary>
internal static class CategoryForms
{
    private const string Page = "/categories";

    public static void MapCategoryForms(this WebApplication app)
    {
        app.MapForm("/categories/add", Page, ([FromForm] string? name, [FromForm] string? group, [FromForm] string? kind, ProsperaApiClient api, CancellationToken ct) =>
            BackAsync(api.CreateCategoryAsync(new() { Name = name ?? "", Group = group ?? "", Kind = KindOf(kind) }, ct)));

        app.MapForm("/categories/{id}/edit", Page, (string id, [FromForm] uint version, [FromForm] string? name, [FromForm] string? group, [FromForm] string? kind, ProsperaApiClient api, CancellationToken ct) =>
            BackAsync(api.UpdateCategoryAsync(new() { Id = id, Version = version, Name = name ?? "", Group = group ?? "", Kind = KindOf(kind) }, ct)));

        app.MapForm("/categories/{id}/archive", Page, (string id, [FromForm] uint version, ProsperaApiClient api, CancellationToken ct) =>
            BackAsync(api.ArchiveCategoryAsync(new() { Id = id, Version = version }, ct)));

        app.MapForm("/categories/{id}/restore", Page, (string id, [FromForm] uint version, ProsperaApiClient api, CancellationToken ct) =>
            BackAsync(api.RestoreCategoryAsync(new() { Id = id, Version = version }, ct)));

        app.MapForm("/categories/{id}/delete", Page, (string id, ProsperaApiClient api, CancellationToken ct) => BackAsync(api.DeleteCategoryAsync(id, ct)));

        app.MapForm("/rules/add", Page, ([FromForm] string? text, [FromForm(Name = "account_id")] string? accountId, [FromForm(Name = "category_id")] string? categoryId, [FromForm(Name = "for_budget_id")] string? budgetId, ProsperaApiClient api, CancellationToken ct) =>
            BackAsync(api.CreateRuleAsync(new() { Text = text ?? "", AccountId = accountId ?? "", CategoryId = categoryId ?? "", ForBudgetId = budgetId ?? "" }, ct)));

        app.MapForm("/rules/{id}/edit", Page, (string id, [FromForm] uint version, [FromForm] string? text, [FromForm(Name = "account_id")] string? accountId, [FromForm(Name = "category_id")] string? categoryId, [FromForm(Name = "for_budget_id")] string? budgetId, ProsperaApiClient api, CancellationToken ct) =>
            BackAsync(api.UpdateRuleAsync(new() { Id = id, Version = version, Text = text ?? "", AccountId = accountId ?? "", CategoryId = categoryId ?? "", ForBudgetId = budgetId ?? "" }, ct)));

        app.MapForm("/rules/{id}/move", Page, (string id, [FromForm] string? direction, ProsperaApiClient api, CancellationToken ct) => BackAsync(MoveAsync(api, id, direction, ct)));

        app.MapForm("/rules/{id}/delete", Page, (string id, ProsperaApiClient api, CancellationToken ct) => BackAsync(api.DeleteRuleAsync(id, ct)));

        app.MapForm("/rules/run", Page, async (ProsperaApiClient api, CancellationToken ct) =>
            Results.Redirect($"{Page}?ran={(await api.ApplyRulesAsync(ct)).ToString(CultureInfo.InvariantCulture)}"));
    }

    /// <summary>One place up or down from where the rule is now, whatever the page showed.</summary>
    private static async Task MoveAsync(ProsperaApiClient api, string id, string? direction, CancellationToken ct)
    {
        var ids = (await api.ListRulesAsync(ct)).Select(r => r.Id).ToList();
        var from = ids.IndexOf(id);
        if (from < 0) throw new ApiNotFoundException();
        var before = direction == "up" ? from - 1 : from + 2;
        if (before < 0 || (direction != "up" && from == ids.Count - 1)) return;
        await api.MoveRuleAsync(new() { Id = id, BeforeRuleId = before < ids.Count ? ids[before] : "" }, ct);
    }

    /// <summary>The page without what it was told the last time.</summary>
    private static async Task<IResult> BackAsync(Task done)
    {
        await done;
        return Results.Redirect(Page);
    }

    private static CategoryKind KindOf(string? kind) => kind switch
    {
        "income" => CategoryKind.Income,
        "spending" => CategoryKind.Spending,
        _ => CategoryKind.Unspecified,
    };
}
