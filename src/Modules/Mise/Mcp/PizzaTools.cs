using System.ComponentModel;
using System.Text.Json;
using Mise.Contracts.Plans.V1;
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
    private const string SavedId = "From list_saved_pizzas.";
    private const string SizeCm = "How big each is across, in centimetres (12 inches is 30). Leave out for the home's usual.";
    private const string Tonight = "How many are eaten that night; the rest can be planned for later days. Leave out to work it out from who's eating.";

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
    [Description("The pizzas the home keeps by name, with their toppings.")]
    public async Task<string> List(CancellationToken ct) => McpJson.Of(("savedPizzas", await api.ListSavedPizzasAsync(ct)));

    [Rpc("CreateSavedPizza", "ParseIngredients")]
    [McpServerTool(Name = "save_pizza", Title = "Save a pizza", Destructive = false, OpenWorld = false)]
    [Description("Keeps a pizza by name, to put on a pizza night again.")]
    public async Task<string> Save(string name, [Description(Toppings)] string[] toppings, CancellationToken ct = default)
    {
        var pizza = new SavedPizza { Name = name };
        pizza.Toppings.AddRange(await api.ParseIngredientsAsync(toppings, ct));
        return McpJson.Of(await api.CreateSavedPizzaAsync(pizza, ct));
    }

    [Rpc("UpdateSavedPizza", "ListSavedPizzas", "ParseIngredients")]
    [McpServerTool(Name = "update_saved_pizza", Title = "Change a saved pizza", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Changes a saved pizza. Only what's given changes; given toppings replace them all. Meals already planned keep theirs.")]
    public async Task<string> Update([Description(SavedId)] string savedPizzaId, string? name = null, [Description(Toppings)] string[]? toppings = null, CancellationToken ct = default)
    {
        var pizza = (await api.ListSavedPizzasAsync(ct)).FirstOrDefault(p => p.Id == savedPizzaId) ?? throw new McpException("That pizza isn't saved.");
        if (name is not null) pizza.Name = name;
        if (toppings is not null)
        {
            pizza.Toppings.Clear();
            pizza.Toppings.AddRange(await api.ParseIngredientsAsync(toppings, ct));
            pizza.WrittenMm = 0;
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

    [Rpc("ListSavedPizzas")]
    private async Task<string> SaysRemove(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct) =>
        $"Remove the saved pizza {AsksFirstAttribute.Named(McpJson.Held(call, "savedPizzaId", await api.ListSavedPizzasAsync(ct), x => x.Id).Name)}.";
}
