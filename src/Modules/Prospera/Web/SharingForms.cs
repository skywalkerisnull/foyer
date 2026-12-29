using Microsoft.AspNetCore.Mvc;
using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

/// <summary>The forms of /settle, and the tap that says whom a purchase was for.</summary>
internal static class SharingForms
{
    private const string UsualPage = "/prospera/settle/usual";

    public static void MapSharingForms(this IEndpointRouteBuilder app)
    {
        app.MapForm("/prospera/transactions/{id}/for", "/prospera/transactions", async Task<IResult> (HttpContext context, string id, [FromForm] uint version, [FromForm(Name = "for_budget_id")] string? budgetId,
            ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.SetForAsync(new() { Ids = { id }, Versions = { version }, ForBudgetId = budgetId ?? "" }, ct);
            if (!context.Request.IsHtmx()) return Results.Redirect(FormPage.Of(context) + "#tx-" + id);
            var (row, names) = (api.GetTransactionAsync(id, ct), HouseholdNames.LoadAsync(api, ct));
            await Task.WhenAll(row, names);
            return new Microsoft.AspNetCore.Http.HttpResults.RazorComponentResult<Components.Shared.TransactionRow>(new { Row = await row, Names = await names, Filter = TransactionFilter.Of(context.Request.Query) });
        });

        app.MapForm("/prospera/settle/on", "/prospera/settle/start", async (IFormCollection form, [FromForm] uint version, ProsperaApiClient api, CancellationToken ct) =>
        {
            var choice = ChoiceOf(form);
            if (HasOther(form)) return FormEndpoints.ShowPage();
            await api.SetSharingAsync(new() { Version = version, Choice = choice }, ct);
            return Results.Redirect(SharingText.Page);
        });

        app.MapForm("/prospera/settle/change", "/prospera/settle/start", async (IFormCollection form, [FromForm] uint version, ProsperaApiClient api, CancellationToken ct) =>
        {
            var choice = ChoiceOf(form);
            if (HasOther(form)) return FormEndpoints.ShowPage();
            await api.SetSharingAsync(new() { Version = version, Choice = choice }, ct);
            return Results.Redirect(SharingText.Page);
        });

        app.MapForm("/prospera/settle/off", SharingText.Page, ([FromForm] uint version, ProsperaApiClient api, CancellationToken ct) =>
            (Task)api.SetSharingAsync(new() { Version = version, Choice = new() }, ct));

        app.MapForm("/prospera/settle/category", UsualPage, ([FromForm(Name = "category_id")] string? categoryId, [FromForm(Name = "for_budget_id")] string? budgetId, ProsperaApiClient api, CancellationToken ct) =>
        {
            var typed = new TypedFields();
            if (string.IsNullOrEmpty(categoryId)) typed.Wrong("category_id", "Choose a category.");
            typed.ThrowIfWrong();
            return api.SetUsualForAsync(new() { CategoryId = categoryId, ForBudgetId = budgetId ?? "" }, ct);
        });

        app.MapForm("/prospera/settle/categories/{id:guid}/clear", UsualPage, (Guid id, ProsperaApiClient api, CancellationToken ct) =>
            api.SetUsualForAsync(new() { CategoryId = id.ToString() }, ct));

        app.MapForm("/prospera/settle/accounts/{id:guid}", UsualPage, (Guid id, [FromForm(Name = "for_budget_id")] string? budgetId, ProsperaApiClient api, CancellationToken ct) =>
            api.SetUsualForAsync(new() { AccountId = id.ToString(), ForBudgetId = budgetId ?? "" }, ct));
    }

    /// <summary>What a form, or the address of a preview, says to turn on: <c>from</c>, <c>category</c>, <c>account-</c> and <c>owed-</c> an id.
    /// <c>offered</c> has every category that could be ticked, so that one that isn't is taken off.</summary>
    public static SharingChoice Read(IEnumerable<KeyValuePair<string, Microsoft.Extensions.Primitives.StringValues>> values, TypedFields typed)
    {
        var all = values.ToDictionary(v => v.Key, v => v.Value);
        var choice = new SharingChoice { On = true, From = typed.Day("from", all.GetValueOrDefault("from")) };
        choice.Categories.AddRange(all.GetValueOrDefault("category").OfType<string>().Where(c => c.Length > 0).Select(c => new UsualFor { Id = c, ForBudgetId = Data.BudgetEntity.JointId.ToString() }));
        var ticked = choice.Categories.Select(c => c.Id).ToHashSet();
        choice.Categories.AddRange(all.GetValueOrDefault("offered").OfType<string>().Where(c => c.Length > 0 && !ticked.Contains(c)).Distinct().Select(c => new UsualFor { Id = c }));
        foreach (var (name, value) in all)
        {
            if (name.StartsWith("account-", StringComparison.Ordinal)) choice.Accounts.Add(new UsualFor { Id = name["account-".Length..], ForBudgetId = value.ToString() });
            if (name.StartsWith("owed-", StringComparison.Ordinal))
            {
                choice.Opening.Add(new OwedAmount { BudgetId = name["owed-".Length..], Cents = Owed(name, value.ToString().Trim()) });
            }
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

    /// <summary>
    /// Whether an amount isn't the one that the figures beside it were worked out with, <c>shown-</c> its id. It is shown again with the new one before
    /// anything is saved, so what a person agrees to is what happens.
    /// </summary>
    private static bool HasOther(IFormCollection form) => form.Any(f => f.Key.StartsWith(Shown, StringComparison.Ordinal)
        && Cents(f.Value.ToString()) != Cents(form["owed-" + f.Key[Shown.Length..]].ToString()));

    /// <summary>Whether a request is such a form.</summary>
    public static bool IsAsking(HttpRequest request) => request.HasFormContentType && request.Form.Keys.Any(k => k.StartsWith(Shown, StringComparison.Ordinal));

    /// <summary>Starts the name of an amount that was shown.</summary>
    public const string Shown = "shown-";

    private static long? Cents(string text) => text.Trim().Length == 0 ? 0 : MoneyText.TryParse(text.Trim(), out var cents) ? cents : null;

    private static SharingChoice ChoiceOf(IFormCollection form)
    {
        var typed = new TypedFields();
        var choice = Read(form, typed);
        choice.WeekNumber = BudgetForms.WeekNumber(form);
        typed.ThrowIfWrong();
        return choice;
    }
}
