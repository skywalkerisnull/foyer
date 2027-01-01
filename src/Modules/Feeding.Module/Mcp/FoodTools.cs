using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using Feeding.Contracts.V1;
using Feeding.Models.Solids;
using Feeding.Module.Web;
using Feeding.Services;
using Foyer;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using FoodState = Feeding.Contracts.V1.FoodState;
using FoodTier = Feeding.Contracts.V1.FoodTier;
using Meal = Feeding.Contracts.V1.Meal;

namespace Feeding.Module.Mcp;

/// <summary>A food in a meal, and how much in words.</summary>
public sealed record FoodInMeal(int FoodId, string? Amount = null);

/// <summary>Foods, meals, allergens and the plan.</summary>
[McpServerToolType, NeedsFeature(Switches.Solids)]
internal sealed class FoodTools(FeedingClient api, Telling tell)
{
    private const string FoodId = "From list_foods.";
    private const string MealId = "From list_baby_meals.";
    private const string Every = "How often to give it, in days. 0 for once only, -1 to go by its kinds.";
    /// <summary>What nobody has said was reacted to, and might be.</summary>
    private const string Unsure = "named_reacted is called after one, and within_reacted is in, or has in it, what was in one: it could be what the reaction was to.";
    private const string MadeFrom = "The foods it's made from, or is a kind of: ids from list_foods.";

    [Rpc("ListFoods", "ListBabies")]
    [McpServerTool(Name = "list_foods", Title = "Foods", ReadOnly = true, OpenWorld = false)]
    [Description("The foods there are, when each was last given, and whether it's due. FOOD_STATE_REACTED is one suspected of a reaction, or made from one, " + Unsure + " Never suggest any of them.")]
    public async Task<string> List([Description("Only those with this in their name.")] string? name = null, [Description("With what's been deleted.")] bool deleted = false, [Description(Telling.Child)] string? child = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child, Switches.Solids));
        return tell.List("foods", (await api.FoodsAsync(tell.Zone, ct, deleted)).Where(f => name is null || f.Name.Contains(name.Trim(), StringComparison.CurrentCultureIgnoreCase)));
    }

    [Rpc("GetFood", "ListBabies")]
    [McpServerTool(Name = "get_food", Title = "One food", ReadOnly = true, OpenWorld = false)]
    [Description("Everything about one food. FOOD_STATE_REACTED is one suspected of a reaction, or made from one, " + Unsure + " Never suggest any of them.")]
    public async Task<string> One([Description(FoodId), IdOf("food")] int id, [Description(Telling.Child)] string? child = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child, Switches.Solids));
        return tell.Of(await api.FoodAsync(id, tell.Zone, ct));
    }

    [Rpc("ListFoodKinds")]
    [McpServerTool(Name = "list_food_kinds", Title = "Kinds of food", ReadOnly = true, OpenWorld = false)]
    [Description("The kinds a food can be, and how often each is meant to be given.")]
    public async Task<string> Kinds(CancellationToken ct) => tell.List("kinds", await api.FoodKindsAsync(ct));

    [Rpc("ListFirstFoods")]
    [McpServerTool(Name = "list_first_foods", Title = "Foods to start with", ReadOnly = true, OpenWorld = false)]
    [Description("Plain foods and common allergens a new list can start with. here is what one is called in the list already. reacted has something a child has reacted to in its name, and isn't added from here. deleted was taken off the list: restore_food brings it back. Not advice on what to give a baby, or when.")]
    public async Task<string> First(CancellationToken ct) => tell.List("foods", await api.FirstFoodsAsync(ct));

    [Rpc("AddFirstFoods")]
    [McpServerTool(Name = "add_first_foods", Title = "Add foods to start with", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Adds foods from list_first_foods. Those already there are left as they are, and so are those that were deleted or are marked reacted. Answers with what was added.")]
    public async Task<string> AddFirst([Description("Names from list_first_foods.")] string[] names, CancellationToken ct) => tell.Say((await api.AddFirstFoodsAsync(names, ct)) is { Count: > 0 } added ? $"Added {string.Join(", ", added)}." : "None were added: they're there already, were deleted, or need adding one at a time.");

    [Rpc("ListAllergens", "ListBabies")]
    [McpServerTool(Name = "list_allergens", Title = "Allergens", ReadOnly = true, OpenWorld = false)]
    [Description("Each allergen, when it or anything made from it was last given, and when it's due again. FOOD_STATE_REACTED is one suspected of a reaction, or made from one, " + Unsure + " Never suggest any of them.")]
    public async Task<string> Allergens([Description(Telling.Child)] string? child = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child));
        var all = await api.AllergensAsync(tell.Zone, ct);
        foreach (var allergen in all) allergen.Foods.Clear(); // list_foods has them
        return tell.List("allergens", all);
    }

    private static string Named(IEnumerable<string> names) => Telling.Named(names);

    /// <summary>About a new name, as the API asks it.</summary>
    private Task<string?> AskNameAsync(string name, IReadOnlyCollection<int> madeFrom, int self, CancellationToken ct) => tell.AskAllAsync(async () => InName(name, madeFrom, self, await EveryFoodAsync(ct)));

    /// <summary>What a name has in it that's been reacted to, and nobody said it's made from.</summary>
    internal static IEnumerable<Food> InName(string name, IReadOnlyCollection<int> madeFrom, int self, IReadOnlyList<Food> foods)
    {
        var known = foods.Where(f => f.Id != self).Select(f => new SolidFood { Id = f.Id, Name = f.Name, HierarchyAsParent = [.. f.UsedIn.Select(id => new SolidFoodHierarchy { ParentId = f.Id, ChildId = id })] }).ToList();
        var named = FoodRules.OnlyNamedIn(name, madeFrom, known, foods.Where(f => f.State == FoodState.Reacted).Select(f => f.Id).ToHashSet()).Select(f => f.Id).ToHashSet();
        return foods.Where(f => named.Contains(f.Id));
    }

    private async Task<IReadOnlyList<Food>> EveryFoodAsync(CancellationToken ct) => await api.FoodsAsync(tell.Zone, ct, deleted: true);

    /// <summary>Sent again because no answer came: it's there already.</summary>
    private static bool IsSent(IReadOnlyDictionary<string, JsonElement> call, IEnumerable<string> made) => Guid.TryParse(Telling.HeldOr<string>(call, "clientId"), out var sent) && made.Contains(sent.ToString());

    [Rpc("CreateFood", "ListBabies")]
    [AsksFirst(Says = nameof(SaysAdd))]
    [McpServerTool(Name = "add_food", Title = "Add a food", Destructive = false, OpenWorld = false)]
    [Description("Adds a food. Look in list_foods first, and say what it's made from. A name with something in it that's been reacted to asks first, unless madeFrom says so.")]
    public async Task<string> Add(string name, [Description("Whether it's a common allergen itself.")] bool allergen = false, [Description(Every)] int? everyDays = null, [Description("From list_food_kinds.")] int[]? kindIds = null, [Description(MadeFrom), IdOf("food")] int[]? madeFrom = null, [Description(Telling.Once)] string? clientId = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.AnyoneAsync());
        return tell.Of(await api.AddAsync(Fill(new() { ClientId = Telling.IdOr(clientId), EvenIfReacted = { tell.Yes }, AlsoIfReacted = { tell.AlsoYes }, Tier = madeFrom is { Length: > 0 } ? FoodTier.Food : FoodTier.Ingredient }, name, allergen, everyDays, kindIds, madeFrom), ct));
    }

    [Rpc("ListFoods", "ListBabies")]
    private async Task<string?> SaysAdd(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct)
    {
        using var whose = tell.Only(await tell.AnyoneAsync());
        var (name, foods) = (Telling.Held<string>(call, "name").Trim(), await EveryFoodAsync(ct));
        return !IsSent(call, foods.Select(f => f.ClientId)) && await AskNameAsync(name, Telling.HeldOr<int[]>(call, "madeFrom") ?? [], 0, ct) is { } question ? tell.Say($"Add the food {AsksFirstAttribute.Named(name)}, with nothing to say it's made from what its name says. {question}") : null;
    }

    [Rpc("GetFood", "UpdateFood", "ListBabies")]
    [AsksFirst(Says = nameof(SaysChange))]
    [McpServerTool(Name = "change_food", Title = "Change a food", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Changes a food. A given list replaces the whole list. Saying it isn't an allergen, or isn't made from something, asks first, and so does a new name with something in it that's been reacted to. Only what's given changes.")]
    public async Task<string> Change([Description(FoodId), IdOf("food")] int id, string? name = null, bool? allergen = null, [Description(Every)] int? everyDays = null, [Description("From list_food_kinds.")] int[]? kindIds = null, [Description(MadeFrom), IdOf("food")] int[]? madeFrom = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.AnyoneAsync());
        return tell.Of(await tell.ChangeAsync<Food>("food", id, f =>
        {
            Fill(f, name, allergen, everyDays, kindIds, madeFrom);
            f.EvenIfReacted.Add(tell.Yes);
            f.AlsoIfReacted.Add(tell.AlsoYes);
        }, ct));
    }

    [Rpc("GetFood", "ListFoods", "ListBabies")]
    private async Task<string?> SaysChange(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct)
    {
        using var whose = tell.Only(await tell.AnyoneAsync());
        var food = await api.FoodAsync(Telling.Held<int>(call, "id"), tell.Zone, ct);
        var (says, foods) = (new List<string>(), await EveryFoodAsync(ct));
        if (food.Allergen && Telling.HeldOr<bool?>(call, "allergen") == false) says.Add("isn't an allergen");
        var from = Telling.HeldOr<int[]>(call, "madeFrom");
        if (from is not null && food.MadeFrom.Except(from).ToHashSet() is { Count: > 0 } off) says.Add($"isn't made from {Words.And([.. foods.Where(f => off.Contains(f.Id)).Select(f => AsksFirstAttribute.Named(f.Name))])}");
        var told = says.Count == 0 ? null : $"Say that {AsksFirstAttribute.Named(food.Name)} {string.Join(" and ", says)}.";
        if (Telling.HeldOr<string>(call, "name")?.Trim() is not { } name || name == food.Name || await AskNameAsync(name, from ?? [.. food.MadeFrom], food.Id, ct) is not { } question) return told is null ? null : tell.Say(told);
        return tell.Say($"{told} Call {AsksFirstAttribute.Named(food.Name)} {AsksFirstAttribute.Named(name)}. {question}".TrimStart());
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

    [Rpc("DeleteFood", "ListBabies")]
    [AsksFirst(Says = nameof(SaysDelete))]
    [McpServerTool(Name = "delete_food", Title = "Delete a food", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Deletes a food. When it was given, and any reaction to it, stay. restore_food brings it back.")]
    public async Task<string> Delete([Description(FoodId), IdOf("food")] int id, CancellationToken ct)
    {
        using var whose = tell.Only(await tell.AnyoneAsync());
        await api.DeleteAsync("food", id, ct);
        return tell.Say("Deleted. restore_food brings it back.");
    }

    [Rpc("GetFood", "ListBabies")]
    private async Task<string?> SaysDelete(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct)
    {
        using var whose = tell.Only(await tell.AnyoneAsync());
        return tell.Say($"Delete the food {AsksFirstAttribute.Named((await api.FoodAsync(Telling.Held<int>(call, "id"), tell.Zone, ct)).Name)}. When it was given, and any reaction to it, stay.");
    }

    [Rpc("RestoreFood", "GetFood", "ListBabies")]
    [McpServerTool(Name = "restore_food", Title = "Restore a food", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Brings back a food that was deleted.")]
    public async Task<string> Restore([Description("From list_foods with deleted."), IdOf("food")] int id, CancellationToken ct)
    {
        using var whose = tell.Only(await tell.AnyoneAsync());
        await api.RestoreAsync("food", id, ct);
        return tell.Of(await api.FoodAsync(id, tell.Zone, ct));
    }

    [Rpc("ListMeals", "ListBabies")]
    [McpServerTool(Name = "list_baby_meals", Title = "Meals", ReadOnly = true, OpenWorld = false)]
    [Description("The meals there are and what's in each. reacted means something in it is suspected of a reaction, " + Unsure + " Never suggest any of them.")]
    public async Task<string> Meals([Description("With what's been deleted.")] bool deleted = false, [Description(Telling.Child)] string? child = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child, Switches.Solids));
        return tell.List("meals", await api.MealsAsync(ct, deleted));
    }

    [Rpc("GetMeal", "ListBabies")]
    [McpServerTool(Name = "get_baby_meal", Title = "One meal", ReadOnly = true, OpenWorld = false)]
    [Description("Everything about one meal. reacted means something in it is suspected of a reaction, " + Unsure + " Never suggest any of them.")]
    public async Task<string> OneMeal([Description(MealId), IdOf("meal")] int id, [Description(Telling.Child)] string? child = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child, Switches.Solids));
        return tell.Of(await api.GetAsync<Meal>("recipe", id, ct));
    }

    [Rpc("CreateMeal", "ListBabies")]
    [AsksFirst(Says = nameof(SaysAddMeal))]
    [McpServerTool(Name = "add_baby_meal", Title = "Add a meal", Destructive = false, OpenWorld = false)]
    [Description("Adds a meal made of foods there already are. One with something in it that's been reacted to asks first.")]
    public async Task<string> AddMeal(string name, FoodInMeal[] foods, string? notes = null, [Description(Telling.Once)] string? clientId = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.AnyoneAsync());
        return tell.Of(await api.AddAsync(Fill(new() { ClientId = Telling.IdOr(clientId), EvenIfReacted = { tell.Yes }, AlsoIfReacted = { tell.AlsoYes } }, name, foods, notes), ct));
    }

    [Rpc("ListFoods", "ListMeals", "ListBabies")]
    private async Task<string?> SaysAddMeal(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct)
    {
        using var whose = tell.Only(await tell.AnyoneAsync());
        var ids = Telling.Held<FoodInMeal[]>(call, "foods").Select(f => f.FoodId).ToHashSet();
        if (IsSent(call, (await api.MealsAsync(ct, deleted: true)).Select(m => m.ClientId)) || await tell.AskAllAsync(async () => (await EveryFoodAsync(ct)).Where(f => ids.Contains(f.Id))) is not { } question) return null;
        return tell.Say($"Add the meal {AsksFirstAttribute.Named(Telling.Held<string>(call, "name"))}. {question}");
    }

    [Rpc("GetMeal", "UpdateMeal", "ListBabies")]
    [AsksFirst(Says = nameof(SaysChangeMeal))]
    [McpServerTool(Name = "change_baby_meal", Title = "Change a meal", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Changes a meal. A given list of foods replaces the whole list. Only what's given changes, and nothing about when it was given. Putting in something that's been reacted to asks first.")]
    public async Task<string> ChangeMeal([Description(MealId), IdOf("meal")] int id, string? name = null, FoodInMeal[]? foods = null, [Description("Leave out to keep them; empty takes them away.")] string? notes = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.AnyoneAsync());
        return tell.Of(await tell.ChangeAsync<Meal>("recipe", id, m =>
        {
            Fill(m, name, foods, notes);
            m.EvenIfReacted.Add(tell.Yes);
            m.AlsoIfReacted.Add(tell.AlsoYes);
        }, ct));
    }

    [Rpc("GetMeal", "ListFoods", "ListBabies")]
    private async Task<string?> SaysChangeMeal(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct)
    {
        using var whose = tell.Only(await tell.AnyoneAsync());
        if (Telling.HeldOr<FoodInMeal[]>(call, "foods") is not { } foods) return null;
        var meal = await api.GetAsync<Meal>("recipe", Telling.Held<int>(call, "id"), ct);
        var added = foods.Select(f => f.FoodId).Except(meal.Foods.Select(f => f.FoodId)).ToHashSet();
        List<Food> these = [];
        var question = await tell.AskAllAsync(async () => these = [.. (await EveryFoodAsync(ct)).Where(f => added.Contains(f.Id))]);
        return question is null ? null : tell.Say($"Put {Named(these.Select(f => f.Name))} in {AsksFirstAttribute.Named(meal.Name)}. {question}");
    }

    private static Meal Fill(Meal m, string? name, FoodInMeal[]? foods, string? notes)
    {
        (m.Name, m.Notes) = (name ?? m.Name, notes ?? m.Notes);
        if (foods is null) return m;
        m.Foods.Clear();
        m.Foods.Add(foods.Select(f => new MealFood { FoodId = f.FoodId, Amount = f.Amount ?? "" }));
        return m;
    }

    [Rpc("DeleteMeal", "ListBabies")]
    [AsksFirst(Says = nameof(SaysDeleteMeal))]
    [McpServerTool(Name = "delete_baby_meal", Title = "Delete a meal", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Deletes a meal from those there are to give. When it was given stays. restore_baby_meal brings it back.")]
    public async Task<string> DeleteMeal([Description(MealId), IdOf("meal")] int id, CancellationToken ct)
    {
        using var whose = tell.Only(await tell.AnyoneAsync());
        await api.DeleteAsync("recipe", id, ct);
        return tell.Say("Deleted. restore_baby_meal brings it back.");
    }

    [Rpc("GetMeal", "ListBabies")]
    private async Task<string?> SaysDeleteMeal(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct)
    {
        using var whose = tell.Only(await tell.AnyoneAsync());
        return tell.Say($"Delete the meal {AsksFirstAttribute.Named((await api.GetAsync<Meal>("recipe", Telling.Held<int>(call, "id"), ct)).Name)}. When it was given stays.");
    }

    [Rpc("RestoreMeal", "GetMeal", "ListBabies")]
    [McpServerTool(Name = "restore_baby_meal", Title = "Restore a meal", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Brings back a meal that was deleted.")]
    public async Task<string> RestoreMeal([Description("From list_baby_meals with deleted."), IdOf("meal")] int id, CancellationToken ct)
    {
        using var whose = tell.Only(await tell.AnyoneAsync());
        await api.RestoreAsync("recipe", id, ct);
        return tell.Of(await api.GetAsync<Meal>("recipe", id, ct));
    }

    [Rpc("ListPlannedMeals", "ListBabies")]
    [McpServerTool(Name = "get_solids_plan", Title = "The plan for solids", ReadOnly = true, OpenWorld = false)]
    [Description("What solids are planned, by day and meal, and what of it has been given. At most 92 days. reacted is suspected of a reaction, " + Unsure + " Never suggest any of them.")]
    public async Task<string> Plan([Description("The first day, YYYY-MM-DD.")] string from, [Description("The last day, YYYY-MM-DD.")] string to, [Description(Telling.Child)] string? child = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child));
        return tell.List("plannedMeals", await api.PlanAsync(Telling.Date(from), Telling.Date(to), ct));
    }

    [Rpc("ListPlannedMeals", "SetPlannedMeal", "ListBabies")]
    [AsksFirst(Says = nameof(SaysPlan))]
    [McpServerTool(Name = "plan_solids", Title = "Plan solids", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Says what's planned for one meal of one day, in place of anything planned for it before: read get_solids_plan first. Nothing in either list means nothing is planned. Never suggest what's been reacted to, which asks first, or what list_foods or list_baby_meals gives with named_reacted or within_reacted, which doesn't. For the others in alsoFor it's added to what they have planned, and nothing of theirs is taken off.")]
    public async Task<string> SetPlan([Description("YYYY-MM-DD.")] string date, DayMeal meal, [Description(FoodId)] int[] foodIds, [Description(MealId)] int[] mealIds, [Description(Telling.Child)] string? child = null, [Description(Telling.AlsoFor)] string[]? alsoFor = null, CancellationToken ct = default)
    {
        var others = await tell.ChildrenAsync(alsoFor);
        using var whose = tell.Only(await tell.ChildAsync(child));
        var day = Telling.Date(date);
        try
        {
            await api.SetPlanAsync(new()
            {
                Date = date, MealOfDay = (MealOfDay)(int)meal, Version = (await PlannedAsync(day, meal, ct))?.Version ?? "", EvenIfReacted = { tell.Yes },
                Items = { foodIds.Select(f => new PlannedItem { FoodId = f }), mealIds.Select(m => new PlannedItem { MealId = m }) },
            }, ct, others.Select(b => b.Id), tell.AlsoYes);
        }
        catch (ApiChangedException)
        {
            throw new McpException("Someone else changed the plan just now. Read it again, then decide.");
        }

        return await PlannedAsync(day, meal, ct) is { } planned ? tell.Of(planned) : tell.Say("Nothing is planned for it now.");
    }

    private async Task<PlannedMeal?> PlannedAsync(DateOnly day, DayMeal meal, CancellationToken ct) => (await api.PlanAsync(day, day, ct)).FirstOrDefault(p => p.MealOfDay == (MealOfDay)(int)meal);

    [Rpc("ListPlannedMeals", "ListFoods", "ListMeals", "ListBabies")]
    private async Task<string?> SaysPlan(IReadOnlyDictionary<string, JsonElement> call, CancellationToken ct)
    {
        var (day, meal) = (Telling.Date(Telling.Held<string>(call, "date")), Telling.Held<DayMeal>(call, "meal"));
        var (first, others) = (await tell.ChildAsync(Telling.HeldOr<string>(call, "child")), await tell.ChildrenAsync(Telling.HeldOr<string[]>(call, "alsoFor")));
        var added = new HashSet<string>();
        if (await tell.AskEachAsync(first, others, true, NewAsync) is not { } question) return null;
        return $"Plan {Named(added)} for {meal.ToString().ToLowerInvariant()} on {day.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)}{await tell.ForAsync(first is null ? others : [first, .. others])}. {question}";

        // What isn't planned for that child already.
        async Task<IEnumerable<Food>> NewAsync()
        {
            var was = (await PlannedAsync(day, meal, ct))?.Items.ToList() ?? [];
            var foodIds = Telling.Held<int[]>(call, "foodIds").Except(was.Where(i => i.HasFoodId).Select(i => i.FoodId)).ToHashSet();
            var mealIds = Telling.Held<int[]>(call, "mealIds").Except(was.Where(i => i.HasMealId).Select(i => i.MealId)).ToHashSet();
            var meals = mealIds.Count == 0 ? [] : (await api.MealsAsync(ct)).Where(m => mealIds.Contains(m.Id)).ToList();
            var foods = (await EveryFoodAsync(ct)).ToDictionary(f => f.Id);
            var single = foods.Values.Where(f => foodIds.Contains(f.Id)).ToList();
            added.UnionWith([.. single.Select(f => f.Name), .. meals.Select(m => m.Name)]);
            return [.. single, .. meals.SelectMany(m => m.Foods).Select(f => foods[f.FoodId])];
        }
    }
}
