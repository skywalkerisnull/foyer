using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Google.Protobuf;
using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Plans.V1;
using Mise.Server.Auth;
using Mise.Server.Infrastructure;
using Mise.Server.Plans;
using Mise.Server.Web.Components.Ui;

namespace Mise.Server.Web;

/// <summary>
/// What a phone keeps for when Mise can't be reached (ADR-0006, ADR-0007). <c>/offline/data</c> is everything the offline
/// cook (<c>js/offline-cook.js</c>) works from, less the recipes, and lists every address <c>sw.js</c> should save with a
/// stamp that changes when its content would. <c>/offline/recipes/{id}</c> is one recipe. Messages are in proto3 JSON, as
/// the API gives them.
/// </summary>
internal static class OfflineEndpoints
{
    private static readonly Microsoft.Extensions.FileProviders.IFileInfo OfflinePage = new MiseModule().Assets.GetFileInfo("offline-cook.html");
    private static readonly JsonFormatter Json = new(JsonFormatter.Settings.Default.WithFormatDefaultValues(true));

    public static void MapOfflineEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/offline/data", async (HttpContext http, MiseApiClient api, TimeProvider clock, IZones zones, BuildId build, CancellationToken ct) =>
        {
            var today = Weeks.Today(clock, zones);
            var plans = PlanWays.For(http);
            var start = Weeks.StartOf(today, plans.WeekStarts);
            var settings = http.RequestServices.GetRequiredService<ISettings>();
            var ways = CookWays.For(http).ToJson();
            ways["newMeal"] = (int)plans.NewMeal;
            ways["weekStarts"] = (int)plans.WeekStarts;
            DateOnly[] starts = [.. Enumerable.Range(0, settings.Get(MiseSettings.KeptOffline)).Select(i => start.AddDays(7 * i))];
            var weeks = new List<Week>();
            foreach (var s in starts) weeks.Add(await api.GetWeekAsync(Weeks.ToText(s), ct));
            var people = await api.ListPeopleAsync(ct);
            var profiles = await api.ListRoastProfilesAsync(ct);
            var recipes = (await api.ListRecipesAsync(null, ct)).Recipes;
            var freezer = await api.ListFreezerBatchesAsync(false, ct);
            var meals = await api.ListSavedMealsAsync(ct);
            var sessions = (await api.ListCookSessionsAsync(ct)).Where(s => s.State == CookSessionState.Active).ToList();

            var entries = weeks.SelectMany(w => w.Entries).ToList();
            var household = string.Join("|", people.Select(p => p.ToString())) + string.Join("|", profiles.Select(p => p.ToString()))
                // What time it is, and which day, is where home is: a home that moves has what's saved made again.
                + Weeks.ToText(today) + zones.Home.Id + SignedIn.Name(http.User) + string.Join(',', MisePolicies.All.Where(p => http.User.May(p.Id)).Select(p => p.Id)) + HouseSettings.LookOf(settings, http)
                + string.Join("|", meals.Select(m => m.Name + m.ShownEquipment + MealChoiceText.Line(m) + string.Join(",", m.Parts.SelectMany(p => p.Choices).Select(c => c.Line.Meal?.RecipeId + c.Line.Name))))
                + PlanRanges.Name(PlanRanges.For(http)) + plans + ways.ToJsonString();
            var plan = household + string.Join("|", weeks.Select(w => w.ToString()));
            var recipeStamp = recipes.ToDictionary(r => r.Id, r => Stamp(build, r.ToString(), household));

            // In the order they matter if the phone goes out of range part way: this week's meals first.
            var saves = new JsonArray();
            void Save(string url, string stamp) => saves.Add(new JsonObject { ["url"] = url, ["stamp"] = stamp });
            var cooking = sessions.Select(s => s.RecipeId)
                .Concat(entries.Where(e => e.Status is MealEntryStatus.Planned or MealEntryStatus.Candidate).OrderBy(e => e.Date, StringComparer.Ordinal)
                    .SelectMany(e => new[] { e.RecipeId, e.FinishRecipeId }))
                .Where(id => id.Length > 0).Distinct().ToList();
            foreach (var id in cooking.Concat(recipes.Select(r => r.Id)).Distinct())
            {
                if (!recipeStamp.TryGetValue(id, out var stamp)) stamp = Stamp(build, id, household);
                Save($"/mise/offline/recipes/{id}", stamp);
                Save($"/mise/recipes/{id}", stamp);
            }

            var first = cooking.Count * 2;
            var days = starts.SelectMany(s => Enumerable.Range(0, 7).Select(s.AddDays)).Where(d => d >= today).ToList();
            foreach (var (d, i) in days.Select((d, i) => (d, i)))
            {
                saves.Insert(first + i, new JsonObject { ["url"] = $"/mise/plan/{Weeks.ToText(Weeks.StartOf(d, plans.WeekStarts))}/day/{Weeks.ToText(d)}", ["stamp"] = Stamp(build, plan) });
            }

            Save("/mise/recipes", Stamp(build, household, string.Concat(recipeStamp.Values)));
            Save("/mise/freezer", Stamp(build, household, string.Join("|", freezer.Select(b => b.ToString())), string.Concat(recipeStamp.Values)));
            Save("/mise/meals", Stamp(build, household));
            Save("/mise/pantry", Stamp(build, household, string.Join("|", (await api.ListPantryItemsAsync(ct)).Select(i => i.ToString()))));
            Save("/mise/takeaway", Stamp(build, household, string.Join("|", (await api.ListTakeawayPlacesAsync(ct)).Select(i => i.ToString()))));
            Save("/mise/people", Stamp(build, household));
            Save("/mise/more", Stamp(build, household));
            if (http.User.May(MisePolicies.Kitchen)) Save("/mise/roasts", Stamp(build, household));

            var data = new JsonObject
            {
                ["today"] = Weeks.ToText(today),
                ["zone"] = zones.Home.Id,
                ["user"] = SignInKey.Of(http.User),
                ["me"] = people.FirstOrDefault(p => p.IsMe)?.Id,
                ["canPlan"] = http.User.May(MisePolicies.Plan),
                ["canMarkCooked"] = http.User.May(MisePolicies.Freezer),
                ["people"] = Array(people),
                ["profiles"] = Array(profiles),
                ["entries"] = Array(entries),
                // What's cooked ahead, and on which day (ADR-0019).
                ["preps"] = Array(weeks.SelectMany(w => w.Preps)),
                ["sessions"] = Array(sessions),
                ["freezer"] = Array(freezer),
                ["recipes"] = new JsonArray([.. recipes.Select(r => new JsonObject { ["id"] = r.Id, ["title"] = r.Title, ["servings"] = r.Servings, ["icon"] = EquipmentText.RecipeIcon(r.ShownEquipment).ToString() })]),
                // Planned with their usual things; those are changed once Mise answers.
                ["meals"] = new JsonArray([.. meals.Select(m => new JsonObject { ["id"] = m.Id, ["name"] = m.Name, ["icon"] = EquipmentText.RecipeIcon(m.ShownEquipment).ToString(), ["what"] = m.HasChoices ? "With its usual things, to change later" : MealChoiceText.Line(m) })]),
                // What the lists draw each recipe's and meal's "icon" with, and "cookIcons" the same for the meals to cook, by id.
                ["icons"] = new JsonObject(EquipmentText.All.Select(e => EquipmentText.Icon(e.Value)).Select(i => KeyValuePair.Create<string, JsonNode?>(i.ToString(), Icons.Markup(i)))),
                ["cookIcons"] = new JsonObject(entries.Select(e => KeyValuePair.Create<string, JsonNode?>(e.Id, MealText.CookIcon(e).ToString()))),
                ["ways"] = ways,
                // A shopping list changes with every tick, so they're asked for each time and have no stamp.
                ["always"] = new JsonArray([.. starts.Select(Weeks.ToText).SelectMany(w => new[] { $"/mise/shopping/{w}", $"/mise/plan/{w}" }).Append(ShopList.Today).Select(u => JsonValue.Create(u))]),
                ["saves"] = saves,
            };
            http.Response.Headers.CacheControl = "no-store";
            return Results.Text(data.ToJsonString(), "application/json");
        }).RequireAuthorization(MisePolicies.Member);

        app.MapGet("/offline/recipes/{id}", async (string id, HttpContext http, MiseApiClient api, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return await api.GetRecipeAsync(id, ct) is { } recipe ? Results.Text(ToKeep(recipe).ToJsonString(), "application/json") : Results.NotFound();
        }).RequireAuthorization(MisePolicies.Member);

        // A cook started on the phone carries on at this address once Mise is back. The page itself holds nothing of ours.
        app.MapGet("/cook/offline", (HttpContext http) =>
        {
            http.Response.Headers.CacheControl = "no-cache";
            return Results.Stream(OfflinePage.CreateReadStream(), "text/html; charset=utf-8");
        }).RequireAuthorization(MisePolicies.Member);
    }

    /// <summary>
    /// The recipe as the API gives it, but for steps that name an ingredient's amount (<see cref="Recipes.StepText"/>): their <c>text</c> is only
    /// words, and what's written is beside it. A phone may save this while it still has the scripts from before a deploy, which show the text.
    /// </summary>
    internal static JsonNode ToKeep(Contracts.Recipes.V1.Recipe recipe)
    {
        var json = JsonNode.Parse(Json.Format(recipe))!;
        foreach (var step in json["method"]!.AsArray())
        {
            var written = step!["text"]!.GetValue<string>();
            if (Recipes.StepText.Plain(written) is var plain && plain == written) continue;
            step["text"] = plain;
            step["written"] = written;
        }

        return json;
    }

    private static JsonArray Array(IEnumerable<IMessage> messages) => new([.. messages.Select(m => JsonNode.Parse(Json.Format(m)))]);

    private static string Stamp(BuildId build, params string[] parts) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(build.Value + string.Join("\n", parts))))[..16].ToString(CultureInfo.InvariantCulture);
}
