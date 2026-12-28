using System.ComponentModel;
using System.Text.Json;
using Feeding.Contracts.V1;
using Feeding.Module.Web;
using Foyer;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Feeding.Module.Mcp;

/// <summary>A food in a meal, and how much in words.</summary>
public sealed record FoodInMeal(int FoodId, string? Amount = null);

/// <summary>Foods, meals, allergens and the plan.</summary>
[McpServerToolType]
internal sealed class FoodTools(FeedingClient api, Telling tell)
{
    private const string FoodId = "From list_foods.";
    private const string MealId = "From list_baby_meals.";
    private const string Every = "How often to give it, in days. 0 for once only, -1 to go by its kinds.";
    private const string MadeFrom = "The foods it's made from, or is a kind of: ids from list_foods.";

    [Rpc("ListFoods")]
    [McpServerTool(Name = "list_foods", Title = "Foods", ReadOnly = true, OpenWorld = false)]
    [Description("The foods there are, when each was last given, and whether it's due. FOOD_STATE_REACTED is one suspected of a reaction, or made from one: never suggest it.")]
    public async Task<string> List([Description("Only those with this in their name.")] string? name = null, [Description("With what's been deleted.")] bool deleted = false, CancellationToken ct = default) =>
        tell.List("foods", (await api.FoodsAsync(tell.Zone, ct, deleted)).Where(f => name is null || f.Name.Contains(name.Trim(), StringComparison.CurrentCultureIgnoreCase)));

    [Rpc("GetFood")]
    [McpServerTool(Name = "get_food", Title = "One food", ReadOnly = true, OpenWorld = false)]
    [Description("Everything about one food.")]
    public async Task<string> One([Description(FoodId), IdOf("food")] int id, CancellationToken ct) => tell.Of(await api.FoodAsync(id, tell.Zone, ct));

    [Rpc("ListFoodKinds")]
    [McpServerTool(Name = "list_food_kinds", Title = "Kinds of food", ReadOnly = true, OpenWorld = false)]
    [Description("The kinds a food can be, and how often each is meant to be given.")]
    public async Task<string> Kinds(CancellationToken ct) => tell.List("kinds", await api.FoodKindsAsync(ct));

    [Rpc("ListAllergens")]
    [McpServerTool(Name = "list_allergens", Title = "Allergens", ReadOnly = true, OpenWorld = false)]
    [Description("Each allergen, when it or anything made from it was last given, and when it's due again. Never suggest one that's FOOD_STATE_REACTED.")]
    public async Task<string> Allergens(CancellationToken ct)
    {
        var all = await api.AllergensAsync(tell.Zone, ct);
        foreach (var allergen in all) allergen.Foods.Clear(); // list_foods has them
        return tell.List("allergens", all);
    }

    [Rpc("CreateFood")]
    [McpServerTool(Name = "add_food", Title = "Add a food", Destructive = false, OpenWorld = false)]
    [Description("Adds a food. Look in list_foods first.")]
    public async Task<string> Add(string name, [Description("Whether it's a common allergen itself.")] bool allergen = false, [Description(Every)] int? everyDays = null, [Description("From list_food_kinds.")] int[]? kindIds = null, [Description(MadeFrom), IdOf("food")] int[]? madeFrom = null, [Description(Telling.Once)] string? clientId = null, CancellationToken ct = default) =>
        tell.Of(await api.AddAsync(Fill(new() { ClientId = Telling.IdOr(clientId), Tier = madeFrom is { Length: > 0 } ? FoodTier.Food : FoodTier.Ingredient }, name, allergen, everyDays, kindIds, madeFrom), ct));

    [Rpc("GetFood", "UpdateFood")]
    [AsksFirst(Says = nameof(SaysChange))]
    [McpServerTool(Name = "change_food", Title = "Change a food", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Changes a food. A given list replaces the whole list. Saying it isn't an allergen, or isn't made from something, asks first. Only what's given changes.")]
    public async Task<string> Change([Description(FoodId), IdOf("food")] int id, string? name = null, bool? allergen = null, [Description(Every)] int? everyDays = null, [Description("From list_food_kinds.")] int[]? kindIds = null, [Description(MadeFrom), IdOf("food")] int[]? madeFrom = null, CancellationToken ct = default) =>
        tell.Of(await tell.ChangeAsync<Food>("food", id, f => Fill(f, name, allergen, everyDays, kindIds, madeFrom), ct));

    [Rpc("GetFood", "ListFoods")]
    private async Task<string?> SaysChange(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct)
    {
        var food = await api.FoodAsync(Telling.Held<int>(call, "id"), tell.Zone, ct);
        var says = new List<string>();
        if (food.Allergen && Telling.HeldOr<bool?>(call, "allergen") == false) says.Add("isn't an allergen");
        if (Telling.HeldOr<int[]>(call, "madeFrom") is { } from && food.MadeFrom.Except(from).ToHashSet() is { Count: > 0 } off)
        {
            says.Add($"isn't made from {Words.And([.. (await api.FoodsAsync(tell.Zone, ct, deleted: true)).Where(f => off.Contains(f.Id)).Select(f => AsksFirstAttribute.Named(f.Name))])}");
        }

        return says.Count == 0 ? null : $"Say that {AsksFirstAttribute.Named(food.Name)} {string.Join(" and ", says)}.";
    }

    private static Food Fill(Food f, string? name, bool? allergen, int? everyDays, int[]? kindIds, int[]? madeFrom)
    {
        (f.Name, f.Allergen) = (name ?? f.Name, allergen ?? f.Allergen);
        if (everyDays is { } days && days >= 0) f.EveryDays = days;
        else if (everyDays is not null) f.ClearEveryDays();
        if (kindIds is not null)
        {
            f.KindIds.Clear();
            f.KindIds.Add(kindIds);
        }

        if (madeFrom is null) return f;
        f.MadeFrom.Clear();
        f.MadeFrom.Add(madeFrom);
        if (madeFrom.Length > 0) f.Tier = FoodTier.Food;
        return f;
    }

    [Rpc("DeleteFood")]
    [AsksFirst(Says = nameof(SaysDelete))]
    [McpServerTool(Name = "delete_food", Title = "Delete a food", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Deletes a food. When it was given, and any reaction to it, stay. restore_food brings it back.")]
    public async Task<string> Delete([Description(FoodId), IdOf("food")] int id, CancellationToken ct)
    {
        await api.DeleteAsync("food", id, ct);
        return "Deleted. restore_food brings it back.";
    }

    [Rpc("GetFood")]
    private async Task<string?> SaysDelete(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct) =>
        $"Delete the food {AsksFirstAttribute.Named((await api.FoodAsync(Telling.Held<int>(call, "id"), tell.Zone, ct)).Name)}. When it was given, and any reaction to it, stay.";

    [Rpc("RestoreFood", "GetFood")]
    [McpServerTool(Name = "restore_food", Title = "Restore a food", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Brings back a food that was deleted.")]
    public async Task<string> Restore([Description("From list_foods with deleted."), IdOf("food")] int id, CancellationToken ct)
    {
        await api.RestoreAsync("food", id, ct);
        return tell.Of(await api.FoodAsync(id, tell.Zone, ct));
    }

    [Rpc("ListMeals")]
    [McpServerTool(Name = "list_baby_meals", Title = "Meals", ReadOnly = true, OpenWorld = false)]
    [Description("The meals there are and what's in each. reacted means something in it is suspected of a reaction: never suggest it.")]
    public async Task<string> Meals([Description("With what's been deleted.")] bool deleted = false, CancellationToken ct = default) => tell.List("meals", await api.MealsAsync(ct, deleted));

    [Rpc("GetMeal")]
    [McpServerTool(Name = "get_baby_meal", Title = "One meal", ReadOnly = true, OpenWorld = false)]
    [Description("Everything about one meal.")]
    public async Task<string> OneMeal([Description(MealId), IdOf("meal")] int id, CancellationToken ct) => tell.Of(await api.GetAsync<Meal>("recipe", id, ct));

    [Rpc("CreateMeal")]
    [McpServerTool(Name = "add_baby_meal", Title = "Add a meal", Destructive = false, OpenWorld = false)]
    [Description("Adds a meal made of foods there already are.")]
    public async Task<string> AddMeal(string name, FoodInMeal[] foods, string? notes = null, [Description(Telling.Once)] string? clientId = null, CancellationToken ct = default) => tell.Of(await api.AddAsync(Fill(new() { ClientId = Telling.IdOr(clientId) }, name, foods, notes), ct));

    [Rpc("GetMeal", "UpdateMeal")]
    [McpServerTool(Name = "change_baby_meal", Title = "Change a meal", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Changes a meal. A given list of foods replaces the whole list. Only what's given changes, and nothing about when it was given.")]
    public async Task<string> ChangeMeal([Description(MealId), IdOf("meal")] int id, string? name = null, FoodInMeal[]? foods = null, [Description("Leave out to keep them; empty takes them away.")] string? notes = null, CancellationToken ct = default) =>
        tell.Of(await tell.ChangeAsync<Meal>("recipe", id, m => Fill(m, name, foods, notes), ct));

    private static Meal Fill(Meal m, string? name, FoodInMeal[]? foods, string? notes)
    {
        (m.Name, m.Notes) = (name ?? m.Name, notes ?? m.Notes);
        if (foods is null) return m;
        m.Foods.Clear();
        m.Foods.Add(foods.Select(f => new MealFood { FoodId = f.FoodId, Amount = f.Amount ?? "" }));
        return m;
    }

    [Rpc("DeleteMeal")]
    [AsksFirst(Says = nameof(SaysDeleteMeal))]
    [McpServerTool(Name = "delete_baby_meal", Title = "Delete a meal", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Deletes a meal from those there are to give. When it was given stays. restore_baby_meal brings it back.")]
    public async Task<string> DeleteMeal([Description(MealId), IdOf("meal")] int id, CancellationToken ct)
    {
        await api.DeleteAsync("recipe", id, ct);
        return "Deleted. restore_baby_meal brings it back.";
    }

    [Rpc("GetMeal")]
    private async Task<string?> SaysDeleteMeal(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct) =>
        $"Delete the meal {AsksFirstAttribute.Named((await api.GetAsync<Meal>("recipe", Telling.Held<int>(call, "id"), ct)).Name)}. When it was given stays.";

    [Rpc("RestoreMeal", "GetMeal")]
    [McpServerTool(Name = "restore_baby_meal", Title = "Restore a meal", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Brings back a meal that was deleted.")]
    public async Task<string> RestoreMeal([Description("From list_baby_meals with deleted."), IdOf("meal")] int id, CancellationToken ct)
    {
        await api.RestoreAsync("recipe", id, ct);
        return tell.Of(await api.GetAsync<Meal>("recipe", id, ct));
    }

    [Rpc("ListPlannedMeals")]
    [McpServerTool(Name = "get_solids_plan", Title = "The plan for solids", ReadOnly = true, OpenWorld = false)]
    [Description("What solids are planned, by day and meal, and what of it has been given. At most 92 days.")]
    public async Task<string> Plan([Description("The first day, YYYY-MM-DD.")] string from, [Description("The last day, YYYY-MM-DD.")] string to, CancellationToken ct) =>
        tell.List("plannedMeals", await api.PlanAsync(Telling.Date(from), Telling.Date(to), ct));

    [Rpc("ListPlannedMeals", "SetPlannedMeal", "ListFoods", "ListMeals")]
    [McpServerTool(Name = "plan_solids", Title = "Plan solids", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Says what's planned for one meal of one day, in place of anything planned for it before: read get_solids_plan first. Nothing in either list means nothing is planned. What's suspected of a reaction can't be added here.")]
    public async Task<string> SetPlan([Description("YYYY-MM-DD.")] string date, DayMeal meal, [Description(FoodId)] int[] foodIds, [Description(MealId)] int[] mealIds, CancellationToken ct = default)
    {
        var day = Telling.Date(date);
        async Task<PlannedMeal?> NowAsync() => (await api.PlanAsync(day, day, ct)).FirstOrDefault(p => p.MealOfDay == (MealOfDay)(int)meal);
        var was = await NowAsync();
        List<string> reacted =
        [
            .. (await api.FoodsAsync(tell.Zone, ct)).Where(f => f.State == FoodState.Reacted && foodIds.Contains(f.Id) && was?.Items.Any(i => i.HasFoodId && i.FoodId == f.Id) != true).Select(f => f.Name),
            .. (await api.MealsAsync(ct)).Where(m => m.Reacted && mealIds.Contains(m.Id) && was?.Items.Any(i => i.HasMealId && i.MealId == m.Id) != true).Select(m => m.Name),
        ];
        if (reacted.Count > 0) throw new McpException($"Not planned: {Words.And(reacted)} may have caused a reaction. Their doctor should say whether to give it again, and then they can plan it in Foyer themselves.");
        try
        {
            await api.SetPlanAsync(new()
            {
                Date = date, MealOfDay = (MealOfDay)(int)meal, Version = was?.Version ?? "",
                Items = { foodIds.Select(f => new PlannedItem { FoodId = f }), mealIds.Select(m => new PlannedItem { MealId = m }) },
            }, ct);
        }
        catch (ApiChangedException)
        {
            throw new McpException("Someone else changed the plan just now. Read it again, then decide.");
        }

        return await NowAsync() is { } planned ? tell.Of(planned) : "Nothing is planned for it now.";
    }
}
