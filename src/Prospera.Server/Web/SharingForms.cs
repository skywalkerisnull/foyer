using Microsoft.AspNetCore.Mvc;
using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

/// <summary>The forms of /settle, and the tap that says whom a purchase was for.</summary>
internal static class SharingForms
{
    public static void MapSharingForms(this WebApplication app)
    {
        app.MapForm("/transactions/{id}/for", "/transactions", async Task<IResult> (HttpContext context, string id, [FromForm(Name = "for_budget_id")] string? budgetId,
            ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.SetForAsync(new() { Ids = { id }, ForBudgetId = budgetId ?? "" }, ct);
            if (!context.Request.IsHtmx()) return Results.Redirect(FormPage.Of(context) + "#tx-" + id);
            var (row, names) = (api.GetTransactionAsync(id, ct), HouseholdNames.LoadAsync(api, ct));
            await Task.WhenAll(row, names);
            return new Microsoft.AspNetCore.Http.HttpResults.RazorComponentResult<Components.Shared.TransactionRow>(new { Row = await row, Names = await names, Filter = TransactionFilter.Of(context.Request.Query) });
        });

        app.MapForm("/settle/on", SharingText.Page, async (IFormCollection form, [FromForm] uint version, ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.SetSharingAsync(new() { Version = version, Choice = ChoiceOf(form) }, ct);
            return Results.Redirect(SharingText.Page);
        });

        app.MapForm("/settle/change", SharingText.Page, (IFormCollection form, [FromForm] uint version, ProsperaApiClient api, CancellationToken ct) =>
            (Task)api.SetSharingAsync(new() { Version = version, Choice = ChoiceOf(form) }, ct));

        app.MapForm("/settle/off", SharingText.Page, ([FromForm] uint version, ProsperaApiClient api, CancellationToken ct) =>
            (Task)api.SetSharingAsync(new() { Version = version, Choice = new() }, ct));

        app.MapForm("/settle/category", SharingText.Page, ([FromForm(Name = "category_id")] string? categoryId, [FromForm(Name = "for_budget_id")] string? budgetId, ProsperaApiClient api, CancellationToken ct) =>
        {
            var typed = new TypedFields();
            if (string.IsNullOrEmpty(categoryId)) typed.Wrong("category_id", "Choose a category.");
            typed.ThrowIfWrong();
            return api.SetUsualForAsync(new() { CategoryId = categoryId, ForBudgetId = budgetId ?? "" }, ct);
        });

        app.MapForm("/settle/categories/{id:guid}/clear", SharingText.Page, (Guid id, ProsperaApiClient api, CancellationToken ct) =>
            api.SetUsualForAsync(new() { CategoryId = id.ToString() }, ct));

        app.MapForm("/settle/accounts/{id:guid}", SharingText.Page, (Guid id, [FromForm(Name = "for_budget_id")] string? budgetId, ProsperaApiClient api, CancellationToken ct) =>
            api.SetUsualForAsync(new() { AccountId = id.ToString(), ForBudgetId = budgetId ?? "" }, ct));
    }

    /// <summary>What a form, or the address of a preview, says to turn on: <c>from</c>, <c>category</c>, <c>account-</c> and <c>owed-</c> an id.</summary>
    public static SharingChoice Read(IEnumerable<KeyValuePair<string, Microsoft.Extensions.Primitives.StringValues>> values, TypedFields typed)
    {
        var all = values.ToDictionary(v => v.Key, v => v.Value);
        var choice = new SharingChoice { On = true, From = typed.Day("from", all.GetValueOrDefault("from")) };
        choice.Categories.AddRange(all.GetValueOrDefault("category").OfType<string>().Where(c => c.Length > 0).Select(c => new UsualFor { Id = c, ForBudgetId = Data.BudgetEntity.JointId.ToString() }));
        foreach (var (name, value) in all)
        {
            if (name.StartsWith("account-", StringComparison.Ordinal)) choice.Accounts.Add(new UsualFor { Id = name["account-".Length..], ForBudgetId = value.ToString() });
            if (name.StartsWith("owed-", StringComparison.Ordinal)) choice.Opening.Add(new OwedAmount { BudgetId = name["owed-".Length..], Cents = Owed(name, value.ToString().Trim()) });
        }

        return choice;

        long Owed(string name, string text)
        {
            if (text.Length == 0) return 0;
            if (MoneyText.TryParse(text, out var cents)) return cents;
            typed.Wrong(name, "Enter an amount, such as 120.50.");
            return 0;
        }
    }

    private static SharingChoice ChoiceOf(IFormCollection form)
    {
        var typed = new TypedFields();
        var choice = Read(form, typed);
        typed.ThrowIfWrong();
        return choice;
    }
}
