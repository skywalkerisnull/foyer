using System.Text.Json;
using System.ComponentModel;
using System.Text.Json.Serialization;
using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Web;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Mise.Server.Mcp;

/// <summary>One step of a recipe's method, as an assistant writes it.</summary>
public sealed record StepInput([property: Description("What to do. Write {flour} where the step says how much of an ingredient it takes: it becomes the amount and the name, \"500 g (4 cups) flour\", at whatever servings are cooked. The name must be one of the recipe's ingredients.")] string Text, [property: Description("How long it takes, for a timer. 0 for none.")] int Minutes = 0,
    [property: Description("For meat timed by weight: minutes per kilo. Minutes is then added on top.")] double MinutesPerKg = 0,
    [property: Description("For a recipe with a roasting guide: the stage of the roast this step is, timed by the guide.")] Stage? Roast = null,
    [property: Description("What the step cooks in, so the cook plan can say when to turn it on or change its temperature. Leave out to keep what an unchanged step had; None for the stove, the bench or anything else.")] CooksIn? CooksIn = null,
    [property: Description("The temperature for the step in °C, 30 to 300, as the household's own appliance reads. 0 for whatever it's already at. Only with CooksIn.")] int Celsius = 0,
    [property: Description("For a step that then waits for hours or days with nothing to do (dough in the fridge, a brine): how long it's best left, in minutes, 60 to 40320. It splits the recipe into parts, each on its own day on the plan. Instead of Minutes.")] int WaitMinutes = 0,
    [property: Description("The least and the most the wait can be, in minutes, when it's flexible. 0 is the same as WaitMinutes.")] int WaitAtLeast = 0,
    int WaitAtMost = 0,
    WaitsIn? WaitsIn = null,
    [property: Description("What the steps before the wait come to, as a reminder would say it: Make the dough.")] string PartName = "");

/// <summary>Where a long wait is.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<WaitsIn>))]
public enum WaitsIn { Fridge = 1, Bench, Freezer }

/// <summary>What a step cooks in, when the cook plan should keep track of its temperature.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CooksIn>))]
public enum CooksIn { None = 0, Oven, AirFryer }

/// <summary>One dish of a saved meal.</summary>
public sealed record DishInput(
    [property: Description("A recipe, from search_recipes.")] string? RecipeId = null,
    [property: Description("Or something simple with no recipe, like steamed greens.")] string? Simple = null,
    [property: Description("Leave out for what the recipe usually is.")] ServedAs? ServedAs = null)
{
    internal Contracts.Plans.V1.SavedDish ToDish() => new() { RecipeId = RecipeId ?? "", Title = Simple ?? "", Course = (Course)(ServedAs ?? 0) };
}

/// <summary>The stages a roasting guide times.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<Stage>))]
public enum Stage { Bench = 1, Oven, Rest }

/// <summary>The household's recipes, and cooking from them.</summary>
[McpServerToolType]
internal sealed class RecipeTools(MiseApiClient api)
{
    [Rpc("ListRecipes")]
    [McpServerTool(Name = "search_recipes", Title = "Search recipes", ReadOnly = true, OpenWorld = false)]
    [Description("The household's recipes, up to 200, as summaries. Searches titles, ingredients and tags.")]
    public async Task<string> Search([Description("Leave out for all of them.")] string? query = null, CancellationToken ct = default) => McpJson.Of(await api.ListRecipesAsync(query, ct));

    [Rpc("GetRecipe", "ListFoodWarnings")]
    [McpServerTool(Name = "get_recipe", Title = "A recipe", ReadOnly = true, OpenWorld = false)]
    [Description("One recipe in full: ingredients, method with step times, servings. A step's text is as written, where {flour} stands for how much flour: read people its shownText, and give text back to update_recipe. An ingredient's second quantity is the same amount measured another way. Also any allergy or dislike it hits in the household.")]
    public async Task<string> Get(string recipeId, CancellationToken ct) =>
        McpJson.Of(("recipe", await FindAsync(recipeId, ct)), ("warnings", await api.ListFoodWarningsAsync([recipeId], null, ct)));

    [Rpc("ListStarterRecipes")]
    [McpServerTool(Name = "list_starter_recipes", Title = "Starter recipes", ReadOnly = true, OpenWorld = false)]
    [Description("The recipes that come with Mise, what each is an example of, and whether the household already has it.")]
    public async Task<string> Starters(CancellationToken ct) => McpJson.Of(await api.ListStarterRecipesAsync(ct));

    [Rpc("AddStarterRecipes")]
    [McpServerTool(Name = "add_starter_recipes", Title = "Add starter recipes", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Copies starter recipes into the household's own, with the products their ingredients are bought as where there are none yet.")]
    public async Task<string> AddStarters([Description("From list_starter_recipes.")] string[] starterIds, bool withProducts = true, CancellationToken ct = default) =>
        McpJson.Of(await api.AddStarterRecipesAsync(new AddStarterRecipesRequest { StarterIds = { starterIds }, WithoutProducts = !withProducts }, ct));

    [Rpc("MatchRecipes", "ListPantryItems")]
    [McpServerTool(Name = "find_recipes_for_ingredients", Title = "What can we make?", ReadOnly = true, OpenWorld = false)]
    [Description("Recipes that use the given ingredients, best match first, with what's missing from each.")]
    public async Task<string> Match([Description("Ingredient names. Leave out to use what's in the pantry, fridge, freezer and garden.")] string[]? ingredients = null, CancellationToken ct = default)
    {
        if (ingredients is null || ingredients.Length == 0)
        {
            ingredients = [.. (await api.ListPantryItemsAsync(ct))
                .Where(i => i.Location != Contracts.Pantry.V1.PantryLocation.Garden || i.InSeason).Select(i => i.Name)];
        }

        return ingredients.Length == 0 ? "The pantry is empty: say which ingredients to use." : McpJson.Of(("matches", await api.MatchRecipesAsync(ingredients, ct)));
    }

    private const string IngredientLines = "One line each, e.g. \"2 cups flour, sifted\". The same amount measured another way goes in brackets, \"500 g flour (4 cups)\", and both grow with the servings. For a choice the cook makes, a line \"Pick from Vegetables:\" starts a group; "
        + "the lines after it, until an empty line or the next \"Pick from\" line, are its options, picked by default unless they start with \"?\" (e.g. \"? 2 carrots\"). "
        + "Only the picked options are bought and cooked. For one thing or another (\"chicken thighs or breast\"), \"Pick one from Chicken:\" with the usual first and \"?\" before the others.";

    private static RecipeAmounts ToAmounts(bool? whole) => whole switch { true => RecipeAmounts.Batches, false => RecipeAmounts.Eaters, null => RecipeAmounts.Unspecified };
    private static SidesOffer ToOffer(bool? sides) => sides switch { true => SidesOffer.Yes, false => SidesOffer.No, null => SidesOffer.Unspecified };

    [Rpc("CreateRecipe", "ParseIngredients")]
    [McpServerTool(Name = "create_recipe", Title = "Add a recipe", Destructive = false, OpenWorld = false)]
    [Description("Saves a new recipe. To take one from a web page, call read_recipe_from_web first and save what it finds with this.")]
    public async Task<string> Create(
        string title,
        int servings,
        [Description(IngredientLines)] string[] ingredients,
        StepInput[] steps,
        string? description = null,
        int prepMinutes = 0,
        int cookMinutes = 0,
        string[]? tags = null,
        [Description("The web page it came from.")] string? sourceUrl = null,
        [Description("Whether it keeps well enough to cook once for several days.")] bool batchable = false,
        [Description("The part of a meal it usually is.")] ServedAs? servedAs = null,
        [Description("Whether starting to cook it offers adding a side. Leave out to go by servedAs.")] bool? offerSides = null,
        [Description("How many it makes, with makesWhat: 24 of \"biscuits\".")] double makes = 0,
        [Description("What makes counts, in the plural.")] string? makesWhat = null,
        [Description("True when it can only be made in whole batches (ice cream), false when any number of servings works. Leave out to go by makes.")] bool? wholeBatchesOnly = null,
        [Description("What it's mainly made with. Leave out to have it worked out from the steps.")] Equipment? madeWith = null,
        [Description("For a roast: its guide, from list_roast_guides.")] string? roastGuideId = null,
        [Description("For a pizza dough: how many bases it makes as written, with pizzaBaseCm. Saying so is what lets a pizza night be planned with it; its steps may then write {size} and {count}, read as how big and how many that night's pizzas are (Divide into {count} equal pieces).")] int pizzaBases = 0,
        [Description("How big each of those bases is across, in centimetres.")] double pizzaBaseCm = 0,
        CancellationToken ct = default)
    {
        var recipe = new Recipe
        {
            Title = title, Servings = servings, Description = description ?? "", PrepMinutes = prepMinutes, CookMinutes = cookMinutes, SourceUrl = sourceUrl ?? "", Batchable = batchable,
            Course = (Course)(servedAs ?? 0),
            SidesOffer = ToOffer(offerSides),
            MakesQuantity = makes,
            MakesUnit = makesWhat ?? "",
            Amounts = ToAmounts(wholeBatchesOnly),
            Equipment = madeWith ?? Equipment.Unspecified,
            RoastProfileId = roastGuideId ?? "",
            Bases = pizzaBases,
            BaseMm = (int)Math.Clamp(Math.Round(pizzaBaseCm * 10), -1, 100_000),
        };
        recipe.Ingredients.AddRange(await api.ParseIngredientsAsync(ingredients, ct));
        recipe.Method.AddRange(steps.Select(s => ToStep(s, [])));
        recipe.Tags.AddRange(tags ?? []);
        return McpJson.Of(await api.CreateRecipeAsync(recipe, ct));
    }

    [Rpc("UpdateRecipe", "ParseIngredients", "GetRecipe")]
    [AsksFirst(Says = nameof(SaysUpdate))]
    [McpServerTool(Name = "update_recipe", Title = "Change a recipe", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Changes a recipe. Only what's given changes; a given list replaces the whole of that list.")]
    public async Task<string> Update(
        string recipeId,
        string? title = null,
        int? servings = null,
        [Description("Every ingredient line, not just the changed ones. " + IngredientLines)] string[]? ingredients = null,
        [Description("Every step, not just the changed ones. A step whose words don't change keeps its roast or per-kilo timing, and what it cooks in unless CooksIn is given. Its photos stay with it too; those of a step whose words change become photos of the dish, and update_recipe_photo puts them back.")] StepInput[]? steps = null,
        string? description = null,
        int? prepMinutes = null,
        int? cookMinutes = null,
        string[]? tags = null,
        bool? batchable = null,
        ServedAs? servedAs = null,
        [Description("Whether starting to cook it offers adding a side.")] bool? offerSides = null,
        [Description("How many it makes, with makesWhat; 0 with an empty makesWhat takes it off.")] double? makes = null,
        string? makesWhat = null,
        [Description("True when it can only be made in whole batches, false when any number of servings works.")] bool? wholeBatchesOnly = null,
        [Description("What it's mainly made with; Unspecified works it out from the steps.")] Equipment? madeWith = null,
        [Description("From list_roast_guides; empty takes it off.")] string? roastGuideId = null,
        [Description("For a pizza dough: how many bases it makes as written, with pizzaBaseCm. Saying so is what lets a pizza night be planned with it; its steps may then write {size} and {count}, read as how big and how many that night's pizzas are (Divide into {count} equal pieces). 0 with a pizzaBaseCm of 0 takes it off.")] int? pizzaBases = null,
        [Description("How big each of those bases is across, in centimetres.")] double? pizzaBaseCm = null,
        string? sourceUrl = null,
        CancellationToken ct = default)
    {
        var recipe = await FindAsync(recipeId, ct);
        if (title is not null) recipe.Title = title;
        if (servings is { } s) recipe.Servings = s;
        if (description is not null) recipe.Description = description;
        if (prepMinutes is { } prep) recipe.PrepMinutes = prep;
        if (cookMinutes is { } cook) recipe.CookMinutes = cook;
        if (batchable is { } b) recipe.Batchable = b;
        if (roastGuideId is not null) recipe.RoastProfileId = roastGuideId;
        if (sourceUrl is not null) recipe.SourceUrl = sourceUrl;
        if (servedAs is { } course) recipe.Course = (Course)course;
        if (makes is { } many) recipe.MakesQuantity = many;
        if (makesWhat is not null) recipe.MakesUnit = makesWhat;
        if (wholeBatchesOnly is not null) recipe.Amounts = ToAmounts(wholeBatchesOnly);
        if (madeWith is { } equipment) recipe.Equipment = equipment;
        if (pizzaBases is { } bases) recipe.Bases = bases;
        if (pizzaBaseCm is { } cm) recipe.BaseMm = (int)Math.Clamp(Math.Round(cm * 10), -1, 100_000);
        if (offerSides is not null) recipe.SidesOffer = ToOffer(offerSides);
        if (ingredients is not null)
        {
            var parsed = await api.ParseIngredientsAsync(ingredients, ct);
            recipe.Ingredients.Clear();
            recipe.Ingredients.AddRange(parsed);
        }

        if (steps is not null)
        {
            var before = recipe.Method.ToList();
            recipe.Steps.Clear();
            recipe.Method.Clear();
            recipe.Method.AddRange(steps.Select(x => ToStep(x, before)));
        }

        if (tags is not null)
        {
            recipe.Tags.Clear();
            recipe.Tags.AddRange(tags);
        }

        return McpJson.Of(await api.UpdateRecipeAsync(recipe, ct));
    }

    [Rpc("ListSavedMeals")]
    [McpServerTool(Name = "list_saved_meals", Title = "Saved meals", ReadOnly = true, OpenWorld = false)]
    [Description("Meals of several dishes kept to plan in one go, like a Sunday roast. Plan one with plan_saved_meal.")]
    public async Task<string> SavedMeals(CancellationToken ct) => McpJson.Of(("savedMeals", await api.ListSavedMealsAsync(ct)));

    [Rpc("CreateSavedMeal")]
    [McpServerTool(Name = "save_meal", Title = "Save a meal", Destructive = false, OpenWorld = false)]
    [Description("Keeps dishes that go together as one meal to plan again.")]
    public async Task<string> SaveMeal([Description("Like Sunday roast.")] string name, DishInput[] dishes, CancellationToken ct = default)
    {
        var meal = new Contracts.Plans.V1.SavedMeal { Name = name };
        meal.Dishes.AddRange(dishes.Select(d => d.ToDish()));
        return McpJson.Of(await api.CreateSavedMealAsync(meal, ct));
    }

    [Rpc("UpdateSavedMeal", "ListSavedMeals")]
    [McpServerTool(Name = "update_saved_meal", Title = "Change a saved meal", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Changes a saved meal. Only what's given changes; given dishes replace them all.")]
    public async Task<string> UpdateMeal([Description("From list_saved_meals.")] string savedMealId, string? name = null, DishInput[]? dishes = null, CancellationToken ct = default)
    {
        var meal = (await api.ListSavedMealsAsync(ct)).FirstOrDefault(m => m.Id == savedMealId) ?? throw new McpException("Not found: check the id with list_saved_meals.");
        if (name is not null) meal.Name = name;
        if (dishes is not null)
        {
            meal.Dishes.Clear();
            meal.Dishes.AddRange(dishes.Select(d => d.ToDish()));
        }

        return McpJson.Of(await api.UpdateSavedMealAsync(meal, ct));
    }

    [Rpc("DeleteSavedMeal")]
    [AsksFirst(Says = nameof(SaysDeleteMeal))]
    [McpServerTool(Name = "delete_saved_meal", Title = "Delete a saved meal", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Deletes a saved meal, not its recipes. Meals already planned from it stay.")]
    public async Task<string> DeleteMeal([Description("From list_saved_meals.")] string savedMealId, CancellationToken ct)
    {
        await api.DeleteSavedMealAsync(savedMealId, ct);
        return "Deleted.";
    }

    [Rpc("DeleteRecipe")]
    [AsksFirst(Says = nameof(SaysDelete))]
    [McpServerTool(Name = "delete_recipe", Title = "Delete a recipe", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Deletes a recipe for good. Check with the person first.")]
    public async Task<string> Delete(string recipeId, CancellationToken ct) => await api.DeleteRecipeAsync(recipeId, ct) ? "Deleted." : "It was already gone.";

    [Rpc("UpdateRecipePhoto")]
    [McpServerTool(Name = "update_recipe_photo", Title = "Change a recipe's photo", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Says what a recipe's photo shows, or which step it's of. get_recipe lists a recipe's photos: the pictures themselves can't be seen here, and only a person can add one, in the app. Only what's given changes.")]
    public async Task<string> UpdatePhoto(
        [Description("From get_recipe.")] string photoId,
        [Description("What it shows, in a few words. Empty for none.")] string? caption = null,
        [Description("The step it's of, from 1; 0 for the finished dish.")] int? stepNumber = null,
        CancellationToken ct = default) => McpJson.Of(await api.UpdateRecipePhotoAsync(photoId, stepNumber, caption, ct));

    [Rpc("OrderRecipePhotos")]
    [McpServerTool(Name = "order_recipe_photos", Title = "Put a recipe's photos in order", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Puts a recipe's photos in the order given; any left out follow as they were. The first that isn't of a step is the main one, shown wherever the recipe is.")]
    public async Task<string> OrderPhotos(string recipeId, [Description("From get_recipe.")] string[] photoIds, CancellationToken ct) => McpJson.Of(new OrderRecipePhotosResponse { Photos = { await api.OrderRecipePhotosAsync(recipeId, photoIds, ct) } });

    [Rpc("DeleteRecipePhoto")]
    [AsksFirst(Says = nameof(SaysDeletePhoto))]
    [McpServerTool(Name = "delete_recipe_photo", Title = "Delete a recipe's photo", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Deletes one photo from a recipe for good. Check with the person first.")]
    public async Task<string> DeletePhoto(string recipeId, [Description("From get_recipe.")] string photoId, CancellationToken ct)
    {
        if ((await FindAsync(recipeId, ct)).Photos.All(p => p.Id != photoId)) return "It isn't one of that recipe's photos, or was already gone.";
        await api.DeleteRecipePhotoAsync(photoId, ct);
        return "Deleted.";
    }

    [Rpc("ImportRecipe")]
    [AsksFirst(Says = nameof(SaysImport))]
    [McpServerTool(Name = "read_recipe_from_web", Title = "Read a recipe from the web", ReadOnly = true, OpenWorld = true)]
    [Description("Reads the recipe on a public web page. Nothing is saved: show it, then use create_recipe.")]
    public async Task<string> Import([Description("The page's full address.")] string url, CancellationToken ct) => McpJson.Of(await api.ImportRecipeAsync(url, ct));

    [Rpc("GetCookPlan", "GetRecipe")]
    [McpServerTool(Name = "get_cook_plan", Title = "When to do what", ReadOnly = true, OpenWorld = false)]
    [Description("A recipe's ingredients scaled to the servings and each step's clock time, worked back from when to eat (or forward from now). Roasts need the weight. A recipe with a long wait comes in parts, each with its day; readyTime is there when it can't be ready by serveAt.")]
    public async Task<string> CookPlan(
        string recipeId,
        [Description("0 for the recipe's own.")] int servings = 0,
        [Description("The meat's weight, for a roast or a per-kilo recipe. Leave out to use the one kept on the planned meal (mealId).")] int weightGrams = 0,
        Done? doneness = null,
        [Description("When to eat, with its offset, e.g. 2026-12-20T18:30:00+10:00. Leave out to start now.")] DateTimeOffset? serveAt = null,
        [Description("The planned meal it's for, from get_week: the dishes served with it are timed too, all ready together.")] string? mealId = null,
        [Description(McpPicks.Description)] string[]? picks = null,
        [Description(McpPicks.WithDescription)] string[]? withRecipeIds = null,
        [Description(McpPicks.WithWeightsDescription)] int[]? withWeightGrams = null,
        [Description(McpPicks.PartDescription)] int startPart = 0,
        CancellationToken ct = default) =>
        McpJson.Of(await api.GetCookPlanAsync(recipeId, servings, weightGrams, doneness.ToDoneness(), serveAt, null, ct, mealId, picks: McpPicks.Of(picks),
            extraDishes: McpPicks.With(withRecipeIds, withWeightGrams), startPart: startPart));

    private async Task<Recipe> FindAsync(string id, CancellationToken ct) =>
        await api.GetRecipeAsync(id, ct) ?? throw new McpException("Not found: check the id with search_recipes.");

    private static RecipeStep ToStep(StepInput step, List<RecipeStep> before)
    {
        // A step given back as it reads is the step as it was written, amounts by name and all.
        bool Same(RecipeStep b) => b.Text == step.Text.Trim() || b.ShownText == step.Text.Trim();
        var same = before.FirstOrDefault(Same);
        var result = step is { Minutes: <= 0, MinutesPerKg: <= 0, Roast: null, WaitMinutes: <= 0 } && before.FirstOrDefault(b => Same(b) && b.Timing?.Kind is StepTimingKind.PerKg or StepTimingKind.RoastGuide or StepTimingKind.LongWait) is { } kept
            ? new RecipeStep { Text = kept.Text, Timing = kept.Timing.Clone() }
            : new RecipeStep
            {
                Text = same?.Text ?? step.Text,
                Timing = step.Roast is { } stage ? new StepTiming { Kind = StepTimingKind.RoastGuide, RoastStage = (RoastStage)stage }
                    : step.WaitMinutes > 0 ? new StepTiming
                    {
                        Kind = StepTimingKind.LongWait, WaitMinutes = step.WaitMinutes, ShortestMinutes = step.WaitAtLeast, LongestMinutes = step.WaitAtMost, WaitPlace = (WaitPlace)(step.WaitsIn ?? 0), PartName = step.PartName,
                    }
                    : step.MinutesPerKg > 0 ? new StepTiming { Kind = StepTimingKind.PerKg, MinutesPerKg = step.MinutesPerKg, PlusMinutes = step.Minutes }
                    : step.Minutes > 0 ? new StepTiming { Kind = StepTimingKind.Fixed, Minutes = step.Minutes } : new StepTiming { Kind = StepTimingKind.None },
            };
        // A temperature with no appliance is passed on as given, so the API's own message says what's missing.
        result.Appliance = step.CooksIn is { } cooks ? (Appliance)cooks : same?.Appliance ?? Appliance.Unspecified;
        result.Celsius = step.CooksIn is null && step.Celsius == 0 && same is not null ? same.Celsius
            : result.Appliance == Appliance.Unspecified && step.CooksIn is not null ? 0 : step.Celsius;
        return result;
    }

    /// <summary>An address can carry words out of the house, whoever wrote them, so it's shown as it would be sent. Null for what's no address: that's refused anyway.</summary>
    private static Task<string?> SaysImport(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct)
    {
        if (!call.TryGetValue("url", out var url) || url.ValueKind != JsonValueKind.String || !Uri.TryCreate(url.GetString()!.Trim(), UriKind.Absolute, out var uri)) return Task.FromResult<string?>(null);
        var whole = new UriBuilder(uri) { Host = uri.IdnHost }.Uri.AbsoluteUri;
        return Task.FromResult<string?>($"Open this page on the web and read the recipe on it: {(whole.Length > 300 ? $"{whole[..300]}… and {whole.Length - 300} characters more" : whole)}");
    }

    [Rpc("GetRecipe", "ListMealEntries")]
    private async Task<string> SaysDelete(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct)
    {
        var it = await HeldAsync(call, ct);
        // Its meals go with it, had and to come.
        var days = (await api.ListMealEntriesOfRecipeAsync(it.Id, ct)).Select(m => m.Date).Distinct().ToList();
        var meals = days.Count switch { 0 => "", <= 6 => $", and take it off the plan on {string.Join(", ", days)}", var n => $", and take it off the plan on {n} days from {days[0]} to {days[^1]}" };
        var photos = it.Photos.Count switch { 0 => "", 1 => " with its photo", var n => $" with its {n} photos" };
        return $"Delete the recipe {AsksFirstAttribute.Named(it.Title)} for good{photos}{meals}.{(days.Count == 0 ? "" : " Dishes served with it then, and leftovers of it, stay on the plan.")}";
    }

    [Rpc("GetRecipe")]
    private async Task<string> SaysDeletePhoto(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct)
    {
        var it = await HeldAsync(call, ct);
        var photo = McpJson.Held(call, "photoId", it.Photos, p => p.Id);
        return $"Delete the photo{(photo.Caption.Length > 0 ? " " + AsksFirstAttribute.Named(photo.Caption) : "")} of {(photo.StepNumber > 0 ? $"step {photo.StepNumber} of " : "")}the recipe {AsksFirstAttribute.Named(it.Title)} for good.";
    }

    /// <summary>Small changes needn't ask. The whole list of ingredients or steps can't be got back.</summary>
    [Rpc("GetRecipe")]
    private async Task<string?> SaysUpdate(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct)
    {
        int? Given(string name) => call.TryGetValue(name, out var list) && list.ValueKind == JsonValueKind.Array ? list.GetArrayLength() : null;
        var (ingredients, steps) = (Given("ingredients"), Given("steps"));
        if (ingredients is null && steps is null) return null;
        var it = await HeldAsync(call, ct);
        var replaced = new[]
        {
            ingredients is { } i ? $"ingredients ({it.Ingredients.Count} now, {i} after)" : null,
            steps is { } s ? $"steps ({it.Steps.Count} now, {s} after)" : null,
        }.OfType<string>();
        return $"Replace the {string.Join(" and ", replaced)} in the recipe {AsksFirstAttribute.Named(it.Title)}. What's there now can't be got back.{Untimed()}";

        string Untimed()
        {
            if (steps is null) return "";
            StepInput[] given;
            try
            {
                given = call["steps"].Deserialize<StepInput[]>(ModelContextProtocol.McpJsonUtilities.DefaultOptions) ?? [];
            }
            catch (JsonException)
            {
                // Then the call itself is refused.
                return "";
            }

            var before = it.Method.ToList();
            var lost = given.Where(s => s?.Text is not null).Count(s => ToStep(s, before).Timing.Kind == StepTimingKind.None && before.Any(b => (b.Text == s.Text.Trim() || b.ShownText == s.Text.Trim()) && b.Timing is { Kind: not (StepTimingKind.None or StepTimingKind.Unspecified) }));
            return lost == 0 ? "" : lost == 1 ? " 1 step with a time now has none after." : $" {lost} steps with a time now have none after.";
        }
    }

    private async Task<Recipe> HeldAsync(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct) =>
        await FindAsync(call.TryGetValue("recipeId", out var id) ? id.ToString() : "", ct);

    [Rpc("ListSavedMeals")]
    private async Task<string> SaysDeleteMeal(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct) =>
        $"Delete the saved meal {AsksFirstAttribute.Named(McpJson.Held(call, "savedMealId", await api.ListSavedMealsAsync(ct), x => x.Id).Name)}. Its recipes stay.";
}
