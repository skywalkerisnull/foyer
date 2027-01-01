using System.Security.Cryptography;
using System.Text;
using Feeding.Contracts.V1;
using Feeding.Module.Auth;
using Feeding.Module.Web.Partials;
using Foyer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Feeding.Module.Web;

/// <summary>A food or a meal logged for today in one press, and that undone.</summary>
internal static class FoodEndpoints
{
    /// <summary>The page something was pressed on, for the way back: "?on=food-12" for its own page, or else what the foods page shows.</summary>
    public static string On(FoodItem item, FoodsAt list) => list.To($"?on={item.Key}");
    public static string LogAt(string on) => "/feeding/foods/log" + on;
    public static string UndoAt(string serving, string on) => $"/feeding/foods/log/{serving}/undo{on}";

    public static void MapFoods(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/foods/first/add", async ([FromForm] IFormCollection form, FeedingClient api, Rights rights, CancellationToken ct) =>
        {
            rights.Need("food");
            var setup = form["setup"] == "true" ? "&setup=true" : "";
            try
            {
                return Results.LocalRedirect(await api.ToAsync($"/feeding/foods/first?added={(await api.AddFirstFoodsAsync(form["names"].OfType<string>(), ct)).Count}{setup}"));
            }
            catch (ApiValidationException)
            {
                return Results.LocalRedirect(await api.ToAsync("/feeding/foods/first?problem=true" + setup));
            }
        }).WithMetadata(new NeedsFeatureAttribute(Switches.Solids));
        routes.MapPost("/foods/log", async ([FromForm] IFormCollection form, FeedingClient api, Household home, Rights rights, Ways ways, HttpRequest request, CancellationToken ct) =>
        {
            rights.Need("solids");
            return await BackAsync(api, request, await LogAsync(form["what"].ToString(), Guid.TryParse(form["client_id"], out var page) ? page : Guid.NewGuid(), api, home, ways, ct));
        }).WithMetadata(new NeedsFeatureAttribute(Switches.Solids));
        routes.MapPost("/foods/log/{kind:regex(^(food|meal)$)}-{id:int}/undo", async (string kind, int id, [FromForm] IFormCollection form, FeedingClient api, Rights rights, HttpRequest request, CancellationToken ct) =>
        {
            _ = form; // Taking a form is what has its token checked.
            rights.Need("solids");
            try
            {
                await api.DeleteAsync(kind == "food" ? "solids" : kind, id, ct);
            }
            catch (ApiNotFoundException)
            {
                // Undone already, which is what was asked for.
            }

            return await BackAsync(api, request, "unlogged");
        }).WithMetadata(new NeedsFeatureAttribute(Switches.Solids));
    }

    /// <summary>What to say of it on the page that's come back to.</summary>
    private static async Task<string> LogAsync(string what, Guid page, FeedingClient api, Household home, Ways ways, CancellationToken ct)
    {
        var item = FoodItem.Of(await api.FoodsAsync(home.Zone.Id, ct), await api.MealsAsync(ct)).FirstOrDefault(i => i.Key == what);
        if (item is null) return "gone";
        // The page may have been open since before the reaction.
        if (!LogFood.May(item)) return "reacted";
        // Pressed again on the page that came back from the first press, or by someone else just now.
        var had = (await api.ServingsAsync(home.Today.AddDays(-1), home.Today, ct)).FirstOrDefault(s => IsNew(s) && (item.Meal is null ? !s.HasMealId && s.Foods.Any(f => f.FoodId == item.Id) : s.HasMealId && s.MealId == item.Id));
        // Theirs may say more than this press would have, so it isn't this one's to undo.
        if (had is not null) return "already-" + had.Id;
        for (var turn = 0; ; turn++)
        {
            // The same press sent twice has the same id, and is recorded once, also when the first answer was lost on the way. What that recorded may
            // have been undone since: then it's a new one, with the next id.
            var id = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"{page} {what} {turn}")).AsSpan(0, 16));
            var request = new CreateServingsRequest { ClientId = (turn < 20 ? id : Guid.NewGuid()).ToString(), TimeZone = home.Zone.Id };
            (item.Meal is null ? request.FoodIds : request.MealIds).Add(item.Id);
            var made = (await api.AddAsync(request, ct))[0];
            if (!made.Deleted) return (IsNew(made) ? "logged-" : "already-") + made.Id;
        }

        bool IsNew(Serving s) => !s.Deleted && (home.UtcNow - s.Time.ToDateTime()).Duration() < TimeSpan.FromMinutes(ways.Get(FeedingSettings.SamePress));
    }

    private static async Task<IResult> BackAsync(FeedingClient api, HttpRequest request, string done) => Results.LocalRedirect(await api.ToAsync(
        request.Query["on"].ToString().Split('-') is [("food" or "meal") and var kind, var id] && int.TryParse(id, out var number) && number > 0 ? FoodsAt.From(request.Query, request.HttpContext.RequestServices.GetRequiredService<Ways>()).To($"/feeding/{kind}s/{number}?done={done}") : FoodsAt.Of(request.Query, request.HttpContext.RequestServices.GetRequiredService<Ways>()).Url(done)));
}
