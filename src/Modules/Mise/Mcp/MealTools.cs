using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using Mise.Contracts.Plans.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Plans;
using Mise.Server.Web;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Mise.Server.Mcp;

/// <summary>A part of a meal.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PartOf>))]
public enum PartOf { Base = 1, Main, Filling, Topping, Side, Sauce, Salad, MixIn, Broth, BreadOrWrap, Seasoning, Garnish }

/// <summary>Something chosen for a part of a meal.</summary>
public sealed record ChosenInput(
    PartOf Part,
    [property: Description("As one of the meal's choices is named, or a plain line with an amount for one person (or one pizza), like \"60 g ham, torn\". Leave out with recipeId.")] string? Item = null,
    [property: Description("A recipe to make for it, from search_recipes.")] string? RecipeId = null,
    [property: Description("True buys it rather than making it, for a choice that can be either.")] bool? Buy = null);

/// <summary>One kind, of a meal that makes several: two green pizzas, four burgers.</summary>
public sealed record EachInput(
    [property: Description("What it's called. A ready-made kind's name with no choices given is that kind.")] string Name,
    int Count = 1, ChosenInput[]? Choices = null);

/// <summary>A part of a saved meal and what it can be.</summary>
public sealed record PartInput(
    PartOf Part, ChoiceInput[] Choices,
    [property: Description("The home's own word for it, like Crust.")] string? Word = null,
    [property: Description("Whether several can be picked. Leave out for what's usual for the part.")] bool? Several = null,
    bool? Required = null,
    [property: Description("Set out for everyone to help themselves.")] bool? AtTable = null,
    [property: Description("For a meal that makes several: the same for all of them, as a pizza's dough is.")] bool? SameForAll = null);

/// <summary>One thing a part can be.</summary>
public sealed record ChoiceInput(
    [property: Description("A plain line with the amount for one, like \"70 g mozzarella\". With recipeId, how much of it one takes; leave out for a serving.")] string? Item = null,
    [property: Description("A recipe that makes it.")] string? RecipeId = null,
    [property: Description("Ticked to begin with.")] bool? Usual = null,
    [property: Description("For a recipe: it can also be bought.")] bool? CanBuy = null);

/// <summary>Meals kept to plan again: of fixed dishes, or of parts to choose from (ADR-0017).</summary>
[McpServerToolType]
internal sealed class MealTools(MiseApiClient api, ISettings settings, IHttpContextAccessor http)
{
    private const string SavedId = "From list_saved_meals.";
    private const string Chosen = "What to have of each part. For a meal that makes several, only what's the same for all of them. Leave out for the usual.";
    private const string Each = "For a meal that makes several, every kind and how many. Leave out for the usual.";

    [Rpc("ListSavedMeals")]
    [McpServerTool(Name = "list_saved_meals", Title = "Saved meals", ReadOnly = true, OpenWorld = false)]
    [Description("The home's meals, like pizza, tacos or a Sunday roast, with their parts and what each part can be. Look here first when someone names a meal. Plan one with plan_saved_meal.")]
    public async Task<string> List([Description("A name, or something in it. Leave out for all of them.")] string? query = null, CancellationToken ct = default) =>
        McpJson.Of(("savedMeals", await api.ListSavedMealsAsync(ct, query)));

    [Rpc("CreateSavedMeal", "ParseIngredients")]
    [McpServerTool(Name = "save_meal", Title = "Save a meal", Destructive = false, OpenWorld = false)]
    [Description("Keeps a meal to plan again: give dishes for one that's always the same, or parts for one with choices.")]
    public async Task<string> Save([Description("Like Sunday roast.")] string name, DishInput[]? dishes = null, PartInput[]? parts = null,
        [Description("Other names it's found by.")] string[]? otherNames = null,
        [Description("For a meal that makes several, each with its own: how many are usual.")] int? makes = null,
        [Description("What one of them is called, like burger. Leave out for pizzas.")] string? oneIs = null, CancellationToken ct = default)
    {
        var meal = new SavedMeal { Name = name };
        meal.Dishes.AddRange((dishes ?? []).Select(d => d.ToDish()));
        meal.OtherNames.AddRange(otherNames ?? []);
        if (makes is { } count) meal.Several = new MealSeveral { Count = count, Each = oneIs ?? "", Sized = string.IsNullOrWhiteSpace(oneIs) };
        meal.Parts.AddRange(await PartsAsync(parts ?? [], meal.Several is not null, ct));
        return McpJson.Of(await api.CreateSavedMealAsync(meal, ct));
    }

    [Rpc("UpdateSavedMeal", "ListSavedMeals", "ParseIngredients")]
    [McpServerTool(Name = "update_saved_meal", Title = "Change a saved meal", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Changes a saved meal. Only what's given changes; given dishes, parts or names replace them all. To add one choice, use add_meal_choice. What's planned already stays as it is.")]
    public async Task<string> Update([Description(SavedId)] string savedMealId, string? name = null, DishInput[]? dishes = null, PartInput[]? parts = null, string[]? otherNames = null, CancellationToken ct = default)
    {
        var meal = await SavedAsync(savedMealId, ct);
        if (name is not null) meal.Name = name;
        if (otherNames is not null)
        {
            meal.OtherNames.Clear();
            meal.OtherNames.AddRange(otherNames);
        }

        // A fixed meal's parts are only its dishes said another way.
        if (!meal.HasChoices || parts is not null) meal.Parts.Clear();
        if (parts is not null) meal.Parts.AddRange(await PartsAsync(parts, meal.Several is not null, ct));
        if (dishes is not null)
        {
            meal.Dishes.Clear();
            meal.Dishes.AddRange(dishes.Select(d => d.ToDish()));
        }

        return McpJson.Of(await api.UpdateSavedMealAsync(meal, ct));
    }

    [Rpc("AddSavedMealChoice", "ParseIngredients")]
    [McpServerTool(Name = "add_meal_choice", Title = "Add a choice to a meal", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Keeps one more thing a part of a saved meal can be, like another pizza topping or a new curry for curry night.")]
    public async Task<string> AddChoice([Description(SavedId)] string savedMealId, PartOf part, ChoiceInput choice, CancellationToken ct = default) =>
        McpJson.Of(await api.AddSavedMealChoiceAsync(new AddSavedMealChoiceRequest { Id = savedMealId, Kind = (MealPartKind)part, Choice = await ChoiceAsync(part, choice, ct) }, ct));

    [Rpc("JoinSavedMeals")]
    [AsksFirst(Says = nameof(SaysJoin))]
    [McpServerTool(Name = "join_saved_meals", Title = "Join saved meals", Destructive = true, OpenWorld = false)]
    [Description("Makes one meal of several that are nearly the same: where they differ becomes a choice. The others go. What's planned already stays.")]
    public async Task<string> Join([Description("Two or more, from list_saved_meals. The first one's choices are the usual ones.")] string[] savedMealIds, [Description("What to call it.")] string name, CancellationToken ct) =>
        McpJson.Of(await api.JoinSavedMealsAsync(savedMealIds, name, preview: false, ct));

    [Rpc("DeleteSavedMeal")]
    [AsksFirst(Says = nameof(SaysDelete))]
    [McpServerTool(Name = "delete_saved_meal", Title = "Delete a saved meal", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Deletes a saved meal, not its recipes. Meals already planned from it stay.")]
    public async Task<string> Delete([Description(SavedId)] string savedMealId, CancellationToken ct)
    {
        await api.DeleteSavedMealAsync(savedMealId, ct);
        return "Deleted.";
    }

    [Rpc("ListStarterMeals")]
    [McpServerTool(Name = "list_starter_meals", Title = "Meals to start with", ReadOnly = true, OpenWorld = false)]
    [Description("Meals with parts that come with Mise, like pizza, tacos and burgers, and can be added to the home's own.")]
    public async Task<string> Starters(CancellationToken ct) => McpJson.Of(("starters", (await api.ListStarterMealsAsync(ct)).Select(s => new StarterSavedMeal { StarterId = s.StarterId, Shows = s.Shows, Added = s.Added, RecipeTitles = { s.RecipeTitles }, Meal = new SavedMeal { Name = s.Meal.Name } })));

    [Rpc("AddStarterMeals")]
    [McpServerTool(Name = "add_starter_meals", Title = "Add meals to start with", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Copies some of the starter meals into the home's own, with the recipes they need. Any it has by that name already are left alone.")]
    public async Task<string> AddStarters([Description("starterIds from list_starter_meals.")] string[] starterIds, CancellationToken ct) => McpJson.Of(await api.AddStarterMealsAsync(starterIds, ct));

    [Rpc("PlanSavedMeal", "ListSavedMeals", "ParseIngredients")]
    [McpServerTool(Name = "plan_saved_meal", Title = "Plan a saved meal", Destructive = false, OpenWorld = false)]
    [Description("Puts a saved meal on the plan: every dish at once, or what's chosen of each part. What's made is cooked with it and the rest is bought.")]
    public async Task<string> Plan([Description(SavedId)] string savedMealId, [Description("The day, YYYY-MM-DD.")] string date,
        [Description("Leave out for the one their new meals start as (usually dinner).")] Meal? meal = null,
        [Description("Leave out to work it out from who's eating.")] int servings = 0,
        [Description("Who's eating, as person ids. Leave out for everyone home.")] string[]? eaterIds = null,
        [Description("Extra portions of the main to cook and freeze.")] int extraToFreeze = 0,
        [Description(Chosen)] ChosenInput[]? choices = null, [Description(Each)] EachInput[]? each = null,
        [Description("True puts it to the vote rather than on the plan.")] bool? suggest = null, CancellationToken ct = default)
    {
        var request = new PlanSavedMealRequest { SavedMealId = savedMealId, Date = date, Slot = meal.Slot(settings, http.HttpContext), Servings = servings, ExtraToFreeze = extraToFreeze, AsOption = suggest == true };
        request.EaterIds.AddRange(eaterIds ?? []);
        if (choices is not null || each is not null)
        {
            var saved = await SavedAsync(savedMealId, ct);
            request.Chosen = await ChosenAsync(ChosenMeals.Usual(saved, "usual", null, settings.Get(MiseSettings.PizzaCount), settings.Get(MiseSettings.PizzaSize)), saved, choices, each, ct);
        }

        return McpJson.Of(("meals", (await api.PlanSavedMealAsync(request, ct)).Entries));
    }

    [Rpc("SetMealEntryChosen", "ListMealEntries", "ListSavedMeals", "ParseIngredients")]
    [McpServerTool(Name = "change_meal_choices", Title = "Change what's in a planned meal", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Changes what was chosen for a planned meal with parts. Given choices replace those for everyone; given kinds replace them all. What's made for it, and the shopping, follow.")]
    public async Task<string> Change([Description("The planned meal's id, from get_week.")] string mealId, [Description(Chosen)] ChosenInput[]? choices = null, [Description(Each)] EachInput[]? each = null, CancellationToken ct = default)
    {
        var entry = (await api.ListMealEntriesAsync(mealId, ct)).FirstOrDefault(e => e.Id == mealId) ?? throw new McpException("Not found: check the id with get_week.");
        var now = new MealChosen { Lines = { entry.Lines } };
        if (entry.Pizza is { } pizza) now.Several = new MealPizza { SizeMm = pizza.SizeMm, Each = pizza.Each, Pizzas = { pizza.Pizzas } };
        if (entry.Pizza is { HasTonight: true } some) now.Several.Tonight = some.Tonight;
        var saved = entry.SavedMealId.Length == 0 ? null : (await api.ListSavedMealsAsync(ct)).FirstOrDefault(m => m.Id == entry.SavedMealId);
        return McpJson.Of(("meals", (await api.SetMealEntryChosenAsync(mealId, await ChosenAsync(now, saved, choices, each, ct), ct)).Entries));
    }

    private async Task<SavedMeal> SavedAsync(string id, CancellationToken ct) =>
        (await api.ListSavedMealsAsync(ct)).FirstOrDefault(m => m.Id == id) ?? throw new McpException("Not found: check the id with list_saved_meals.");

    /// <summary><paramref name="now"/> with what's given put in its place.</summary>
    private async Task<MealChosen> ChosenAsync(MealChosen now, SavedMeal? saved, ChosenInput[]? choices, EachInput[]? each, CancellationToken ct)
    {
        if (choices is not null)
        {
            var lines = new List<Ingredient>();
            foreach (var choice in choices) lines.Add(await LineAsync(choice, saved, ct));
            now.Lines.Clear();
            now.Lines.AddRange(lines);
        }

        if (each is null) return now;
        if (now.Several is null) throw new McpException("That meal is the same for everyone: give choices.");
        var kinds = new List<Pizza>();
        foreach (var one in each)
        {
            var kind = new Pizza { Name = one.Name, Count = one.Count };
            if (one.Choices is not null)
            {
                foreach (var choice in one.Choices) kind.Toppings.Add(await LineAsync(choice, saved, ct));
                // As the meal's own choices are written, so they're for the size it says.
                kind.WrittenMm = saved?.Several?.WrittenMm ?? 0;
            }
            else if (now.Several.Pizzas.FirstOrDefault(p => PizzaRules.Key(p.Name) == PizzaRules.Key(one.Name)) is { } there) (kind.WrittenMm, _) = (there.WrittenMm, Fill(kind, there.Toppings));
            else if (saved?.Kinds.FirstOrDefault(k => PizzaRules.Key(k.Name) == PizzaRules.Key(one.Name)) is { } ready) (kind.WrittenMm, _) = (ready.WrittenMm, Fill(kind, ready.Toppings));
            else throw new McpException($"{one.Name} isn't a ready-made kind: give its choices.");
            kinds.Add(kind);
        }

        now.Several.Pizzas.Clear();
        now.Several.Pizzas.AddRange(kinds);
        return now;

        static bool Fill(Pizza kind, IEnumerable<Ingredient> lines)
        {
            kind.Toppings.AddRange(lines);
            return true;
        }
    }

    /// <summary>One of the meal's own choices, by its name or recipe; or what's given, as it is.</summary>
    private async Task<Ingredient> LineAsync(ChosenInput input, SavedMeal? saved, CancellationToken ct)
    {
        var typed = string.IsNullOrWhiteSpace(input.Item) ? null : (await api.ParseIngredientsAsync([input.Item], ct)).FirstOrDefault();
        if (typed is null && string.IsNullOrEmpty(input.RecipeId)) throw new McpException("Each choice needs an item or a recipeId.");
        var parts = saved?.Parts.Where(p => p.Kind == (MealPartKind)input.Part).ToList() ?? [];
        var own = parts.SelectMany(p => p.Choices.Select(c => (Part: p, Choice: c)))
            .FirstOrDefault(c => input.RecipeId is { Length: > 0 } id ? c.Choice.Line.Meal?.RecipeId == id : ShoppingListBuilder.Key(c.Choice.Line.Name) == ShoppingListBuilder.Key(typed!.Name));
        var line = own.Choice is null ? typed ?? new Ingredient() : ChosenMeals.Line(own.Part, own.Choice);
        if (own.Choice is not null && typed is { HasQuantity: true }) (line.Quantity, line.Unit, line.SecondUnit) = (typed.Quantity, typed.Unit, "");
        line.Meal ??= new MealLine { Part = (MealPartKind)input.Part, Word = parts.FirstOrDefault()?.Word ?? "", AtTable = parts.FirstOrDefault()?.AtTable ?? false, RecipeId = input.RecipeId ?? "" };
        // Said, it's as said. One of the meal's own is otherwise made or bought as it usually is, and any other recipe is made.
        if (input.Buy is not null || own.Choice is null) line.Meal.Make = line.Meal.RecipeId.Length > 0 && input.Buy != true;
        return line;
    }

    private async Task<IReadOnlyList<SavedMealPart>> PartsAsync(PartInput[] parts, bool several, CancellationToken ct)
    {
        var made = new List<SavedMealPart>();
        foreach (var input in parts)
        {
            var usual = PartKinds.Of((MealPartKind)input.Part);
            var part = new SavedMealPart { Kind = usual.Kind, Word = input.Word ?? "", PickMany = input.Several ?? usual.PickMany, Required = input.Required == true, AtTable = input.AtTable == true, Shared = several && (input.SameForAll ?? usual.Shared) };
            foreach (var choice in input.Choices) part.Choices.Add(await ChoiceAsync(input.Part, choice, ct));
            made.Add(part);
        }

        return made;
    }

    private async Task<SavedMealChoice> ChoiceAsync(PartOf part, ChoiceInput input, CancellationToken ct)
    {
        var line = string.IsNullOrWhiteSpace(input.Item) ? new Ingredient() : (await api.ParseIngredientsAsync([input.Item], ct)).FirstOrDefault() ?? new Ingredient();
        line.Meal = new MealLine { Part = (MealPartKind)part, RecipeId = input.RecipeId ?? "", Make = !string.IsNullOrEmpty(input.RecipeId) };
        var choice = new SavedMealChoice { Line = line };
        // Left out of one that's there already, they stay as they were.
        if (input.Usual is { } usual) choice.Usual = usual;
        if (input.CanBuy is { } canBuy) choice.CanBuy = canBuy;
        return choice;
    }

    [Rpc("ListSavedMeals")]
    private async Task<string> SaysJoin(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct)
    {
        var all = await api.ListSavedMealsAsync(ct);
        var ids = call.TryGetValue("savedMealIds", out var given) && given.ValueKind == JsonValueKind.Array ? given.EnumerateArray().Select(i => i.GetString() ?? "").ToList() : [];
        var names = ids.Select(id => AsksFirstAttribute.Named((all.FirstOrDefault(m => m.Id == id) ?? throw new McpException("Not found: check the ids with list_saved_meals.")).Name));
        return $"Join {string.Join(", ", names)} into one meal called {AsksFirstAttribute.Named(call.TryGetValue("name", out var name) ? name.GetString() ?? "" : "")}. Where they differ becomes a choice.";
    }

    [Rpc("ListSavedMeals")]
    private async Task<string> SaysDelete(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct) =>
        $"Delete the saved meal {AsksFirstAttribute.Named(McpJson.Held(call, "savedMealId", await api.ListSavedMealsAsync(ct), x => x.Id).Name)}. Its recipes stay.";
}
