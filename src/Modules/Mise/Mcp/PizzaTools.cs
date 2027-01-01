using System.ComponentModel;
using System.Text.Json;
using Mise.Contracts.Plans.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Plans;
using Mise.Server.Web;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Mise.Server.Mcp;

/// <summary>Pizza nights and the pizzas kept by name (ADR-0016).</summary>
[McpServerToolType]
internal sealed class PizzaTools(MiseApiClient api, ISettings settings, IHttpContextAccessor http)
{
    private const string Toppings = "One line each for one pizza of the home's usual size, e.g. \"100 g mozzarella, torn\".";
    private const string MealId = "The pizza meal's id, from get_week.";
    private const string SavedId = "From list_saved_pizzas, or a saved meal's kinds.";
    private const string KindOf = "A saved meal's id (list_saved_meals), for its kinds. Leave out for pizzas.";
    private const string SizeCm = "How big each is across, in centimetres (12 inches is 30). Leave out for the home's usual.";
    private const string Tonight = "How many are eaten that night; the rest can be planned for later days. Leave out to work it out from who's eating.";

    private const string Made = "For a favourite (savedMealId of a meal that's the same for everyone): how the recipes made in it are, where that isn't as usual.";

    /// <summary>How a recipe in a favourite is made.</summary>
    internal sealed record MadeInput(
        [property: Description("The recipe's id: one that's made in it.")] string RecipeId,
        [property: Description("From its \"pick from these\" groups, the names to use. Leave out for the usual; [] picks none.")] string[]? Picks = null,
        [property: Description("For a roast: how well done. Leave out for the usual.")] Done? Doneness = null)
    {
        internal FavouriteRecipe ToMade() => new() { RecipeId = RecipeId, Picks = McpPicks.Of(Picks), Doneness = Doneness.ToDoneness() };
    }

    /// <summary>One kind of pizza to make.</summary>
    internal sealed record PizzaInput(
        [property: Description("Like Margherita. A saved pizza's name with no toppings given takes the saved one's.")] string Name,
        [property: Description("How many of it.")] int Count = 1,
        [property: Description(Toppings)] string[]? Toppings = null);

    [Rpc("CreateMealEntry", "ListRecipes", "ListSavedPizzas", "ParseIngredients")]
    [McpServerTool(Name = "plan_pizza", Title = "Plan a pizza night", Destructive = false, OpenWorld = false)]
    [Description("Plans homemade pizza: a dough, how big, and which pizzas. Dough and toppings are bought and cooked for the number made, whoever is eating. A dough is a recipe that says what bases it makes "
        + "(pizzaBases on create_recipe and update_recipe). If the answer's pizza.spare is more than 0, those are left over: offer to plan them with plan_leftover_pizza.")]
    public async Task<string> Plan(
        [Description("The day, YYYY-MM-DD.")] string date,
        PizzaInput[] pizzas,
        [Description("Leave out for the one their new meals start as (usually dinner).")] Meal? meal = null,
        [Description("The dough's recipe id. Leave out when the home has only one.")] string? doughRecipeId = null,
        [Description(SizeCm)] double? sizeCm = null,
        [Description(Tonight)] int? eatenThatNight = null,
        [Description("When it's served, as HH:mm (24-hour).")] string? serveTime = null,
        [Description("True puts it to the vote rather than on the plan.")] bool suggest = false,
        CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(doughRecipeId))
        {
            var doughs = await api.ListDoughsAsync(ct);
            if (doughs.Count == 0) throw new McpException("No recipe says what pizza bases it makes yet. Set pizzaBases on the dough's recipe with update_recipe.");
            if (doughs.Count > 1) throw new McpException($"Which dough? {string.Join(", ", doughs.Select(d => $"{AsksFirstAttribute.Named(d.Title)} ({d.Id})"))}.");
            doughRecipeId = doughs[0].Id;
        }

        return McpJson.Of(await api.CreateMealEntryAsync(new MealEntry
        {
            Kind = MealKind.Recipe, RecipeId = doughRecipeId, Date = date, Slot = meal.Slot(settings, http.HttpContext), ServeTime = serveTime ?? "",
            Status = suggest ? MealEntryStatus.Candidate : MealEntryStatus.Planned, Pizza = await MealAsync(pizzas, Mm(sizeCm), eatenThatNight, null, ct),
        }, ct));
    }

    [Rpc("SetMealEntryPizza", "ListMealEntries", "ListSavedPizzas", "ParseIngredients")]
    [McpServerTool(Name = "change_pizza_meal", Title = "Change a pizza night", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Changes a planned pizza meal's pizzas, size, dough or how many are eaten that night. Only what's given changes; given pizzas replace them all. pizza.short in the answer says how many more are planned for that night and later days than are made.")]
    public async Task<string> Change(
        [Description(MealId)] string mealId,
        [Description("Every kind, not just the changed ones. One already on the meal keeps its toppings unless they're given.")] PizzaInput[]? pizzas = null,
        [Description(SizeCm)] double? sizeCm = null,
        [Description("How many are eaten that night; -1 goes back to working it out from who's eating.")] int? eatenThatNight = null,
        [Description("Another dough's recipe id.")] string? doughRecipeId = null,
        CancellationToken ct = default)
    {
        var now = (await api.ListMealEntriesAsync(mealId, ct)).FirstOrDefault(e => e.Id == mealId)?.Pizza ?? throw new McpException("That isn't a pizza meal.");
        var size = Mm(sizeCm) is > 0 and var mm ? mm : now.SizeMm;
        var changed = pizzas is null ? new MealPizza { SizeMm = size, Pizzas = { now.Pizzas } } : await MealAsync(pizzas, size, null, now, ct);
        if (eatenThatNight is { } typed)
        {
            if (typed >= 0) changed.Tonight = typed;
        }
        else if (now.HasTonight)
        {
            changed.Tonight = now.Tonight;
        }

        return McpJson.Of(await api.SetMealEntryPizzaAsync(mealId, changed, doughRecipeId ?? "", ct));
    }

    [Rpc("CreateMealEntry")]
    [McpServerTool(Name = "plan_leftover_pizza", Title = "Plan pizza left over", Destructive = false, OpenWorld = false)]
    [Description("Plans pizzas left over from a planned pizza meal for a later day. They're already bought and made with that meal.")]
    public async Task<string> Later(
        [Description(MealId)] string mealId,
        [Description("The later day, YYYY-MM-DD.")] string date,
        int count,
        [Description("Which kind, by its name on the meal. Leave out for any of them.")] string? name = null,
        [Description("Leave out for the one their new meals start as (usually dinner).")] Meal? meal = null,
        CancellationToken ct = default) =>
        McpJson.Of(await api.CreateMealEntryAsync(new MealEntry
        {
            Kind = MealKind.Leftovers, LeftoversOfEntryId = mealId, Date = date, Slot = meal.Slot(settings, http.HttpContext), LeftoverPizzas = { new LeftoverPizza { Name = name ?? "", Count = count } },
        }, ct));

    [Rpc("ListSavedPizzas")]
    [McpServerTool(Name = "list_saved_pizzas", Title = "Saved pizzas", ReadOnly = true, OpenWorld = false)]
    [Description("The pizzas the home keeps by name, with their toppings. With savedMealId, another saved meal's kinds instead: its ready-made burgers, or the ways the home likes to have a roast.")]
    public async Task<string> List([Description(KindOf)] string? savedMealId = null, CancellationToken ct = default) => McpJson.Of(("savedPizzas", await api.ListSavedPizzasAsync(ct, savedMealId)));

    [Rpc("CreateSavedPizza", "ParseIngredients", "ListSavedMeals")]
    [McpServerTool(Name = "save_pizza", Title = "Save a pizza", Destructive = false, OpenWorld = false)]
    [Description("Keeps a pizza by name, to put on a pizza night again. With savedMealId it's a kind of that meal instead: a burger, or for a meal that's the same for everyone a way of having it, with what's chosen of every part as the toppings.")]
    public async Task<string> Save(string name, [Description(Toppings)] string[] toppings, [Description(KindOf)] string? savedMealId = null, [Description(Made)] MadeInput[]? made = null, CancellationToken ct = default)
    {
        var meal = string.IsNullOrEmpty(savedMealId) ? null : (await api.ListSavedMealsAsync(ct)).FirstOrDefault(m => m.Id == savedMealId) ?? throw new McpException("That saved meal isn't there.");
        var pizza = new SavedPizza { Name = name, SavedMealId = savedMealId ?? "", Made = { (made ?? []).Select(m => m.ToMade()) } };
        pizza.Toppings.AddRange(Placed(await api.ParseIngredientsAsync(toppings, ct), meal));
        return McpJson.Of(await api.CreateSavedPizzaAsync(pizza, ct));
    }

    [Rpc("UpdateSavedPizza", "ListSavedPizzas", "ParseIngredients", "ListSavedMeals")]
    [McpServerTool(Name = "update_saved_pizza", Title = "Change a saved pizza", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Changes a saved pizza. Only what's given changes; given toppings replace them all, and so does made. Meals already planned keep theirs.")]
    public async Task<string> Update([Description(SavedId)] string savedPizzaId, string? name = null, [Description(Toppings)] string[]? toppings = null, [Description(Made)] MadeInput[]? made = null, CancellationToken ct = default)
    {
        var meals = await api.ListSavedMealsAsync(ct);
        var pizza = (await api.ListSavedPizzasAsync(ct)).Concat(meals.SelectMany(m => m.Kinds)).FirstOrDefault(p => p.Id == savedPizzaId) ?? throw new McpException("That isn't saved.");
        if (name is not null) pizza.Name = name;
        if (toppings is not null)
        {
            pizza.Toppings.Clear();
            pizza.Toppings.AddRange(Placed(await api.ParseIngredientsAsync(toppings, ct), meals.FirstOrDefault(m => m.Id == pizza.SavedMealId)));
            pizza.WrittenMm = 0;
            // What was said of a recipe goes when the recipe does.
            var stay = pizza.Made.Where(m => pizza.Toppings.Any(t => MealLines.IsMade(t) && t.Meal.RecipeId == m.RecipeId)).ToList();
            pizza.Made.Clear();
            pizza.Made.AddRange(stay);
        }

        if (made is not null)
        {
            pizza.Made.Clear();
            pizza.Made.AddRange(made.Select(m => m.ToMade()));
        }

        return McpJson.Of(await api.UpdateSavedPizzaAsync(pizza, ct));
    }

    [Rpc("DeleteSavedPizza")]
    [AsksFirst(Says = nameof(SaysRemove))]
    [McpServerTool(Name = "remove_saved_pizza", Title = "Remove a saved pizza", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Removes a saved pizza. Meals already planned with it don't change.")]
    public async Task<string> Remove([Description(SavedId)] string savedPizzaId, CancellationToken ct)
    {
        await api.DeleteSavedPizzaAsync(savedPizzaId, ct);
        return "Removed.";
    }

    [Rpc("ListStarterPizzas")]
    [McpServerTool(Name = "list_starter_pizzas", Title = "Pizzas to start with", ReadOnly = true, OpenWorld = false)]
    [Description("Pizzas that come with Mise and can be added to the home's saved ones.")]
    public async Task<string> Starters(CancellationToken ct) => McpJson.Of(("starters", await api.ListStarterPizzasAsync(ct)));

    [Rpc("AddStarterPizzas")]
    [McpServerTool(Name = "add_starter_pizzas", Title = "Add pizzas to start with", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Copies some of the starter pizzas into the home's saved ones. Any it has by that name already are left alone.")]
    public async Task<string> AddStarters([Description("starterIds from list_starter_pizzas.")] string[] starterIds, CancellationToken ct) => McpJson.Of(("savedPizzas", (await api.AddStarterPizzasAsync(starterIds, ct)).SavedPizzas));

    /// <summary>What's given that's one of the meal's own choices, as that choice: with its part, and its recipe when it has one.</summary>
    private static IEnumerable<Ingredient> Placed(IEnumerable<Ingredient> lines, SavedMeal? meal) => lines.Select(line =>
    {
        if (meal?.Parts.SelectMany(p => p.Choices.Select(c => (Part: p, Choice: c))).FirstOrDefault(c => ShoppingListBuilder.Key(c.Choice.Line.Name) == ShoppingListBuilder.Key(line.Name)) is not { Choice: not null } own) return line;
        var placed = ChosenMeals.Line(own.Part, own.Choice);
        if (line.HasQuantity) (placed.Quantity, placed.Unit, placed.OriginalText) = (line.Quantity, line.Unit, "");
        return placed;
    });

    /// <summary>0 for the home's usual; one too big to be a size is left for the API to refuse.</summary>
    private static int Mm(double? cm) => cm is { } size ? (int)Math.Clamp(Math.Round(size * 10), -1, 100_000) : 0;

    /// <summary>What's to be made. A kind with no toppings given takes them from the meal as it is, else from the saved pizza of its name.</summary>
    private async Task<MealPizza> MealAsync(PizzaInput[] pizzas, int sizeMm, int? tonight, MealPizza? now, CancellationToken ct)
    {
        var meal = new MealPizza { SizeMm = sizeMm };
        if (tonight is { } said) meal.Tonight = said;
        IReadOnlyList<SavedPizza> saved = pizzas.Any(p => p.Toppings is null) ? await api.ListSavedPizzasAsync(ct) : [];
        foreach (var input in pizzas)
        {
            var pizza = new Pizza { Name = input.Name, Count = input.Count };
            if (input.Toppings is not null) pizza.Toppings.AddRange(await api.ParseIngredientsAsync(input.Toppings, ct));
            else if (now?.Pizzas.FirstOrDefault(p => PizzaRules.Key(p.Name) == PizzaRules.Key(input.Name)) is { } there) Fill(pizza, there.Toppings, there.WrittenMm);
            else if (saved.FirstOrDefault(p => PizzaRules.Key(p.Name) == PizzaRules.Key(input.Name)) is { } kept) Fill(pizza, kept.Toppings, kept.WrittenMm);
            meal.Pizzas.Add(pizza);
        }

        return meal;
    }

    private static void Fill(Pizza pizza, IEnumerable<Contracts.Recipes.V1.Ingredient> toppings, int writtenMm)
    {
        pizza.Toppings.AddRange(toppings);
        pizza.WrittenMm = writtenMm;
    }

    [Rpc("ListSavedPizzas", "ListSavedMeals")]
    private async Task<string> SaysRemove(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct) =>
        $"Remove the saved pizza {AsksFirstAttribute.Named(McpJson.Held(call, "savedPizzaId", [.. (await api.ListSavedPizzasAsync(ct)).Concat((await api.ListSavedMealsAsync(ct)).SelectMany(m => m.Kinds)).DistinctBy(x => x.Id)], x => x.Id).Name)}.";
}
