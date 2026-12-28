using System.ComponentModel;
using Feeding.Contracts.V1;
using Feeding.Module.Web;
using Foyer;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Feeding.Module.Mcp;

/// <summary>Everything eaten together, changed as one.</summary>
[McpServerToolType, NeedsFeature(Switches.Solids)]
internal sealed class SittingTools(FeedingClient api, Telling tell)
{
    private const string Id = "Anything eaten in it, as list_entries gives it, such as food-12 or meal-7.";

    [Rpc("GetSitting", "ListBabies")]
    [McpServerTool(Name = "get_sitting", Title = "Look at what was eaten together", ReadOnly = true, OpenWorld = false)]
    [Description("Everything eaten along with a food or a meal: at the same time, for the same meal of the day.")]
    public async Task<string> Get([Description(Id)] string id, [Description(Telling.Child)] string? child = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child));
        return tell.Of(await api.SittingAsync(id, ct));
    }

    [Rpc("GetSitting", "UpdateSitting", "ListBabies")]
    [McpServerTool(Name = "change_sitting", Title = "Change what was eaten together", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Adds foods and meals to what was eaten at one sitting, takes some off, or changes when it was, which meal of the day, or its notes, for all of it at once. Only what's given changes. A reaction to a food stays when it's taken off. restore_sitting brings back what was taken off.")]
    public async Task<string> Change([Description(Id)] string id, [Description("From list_foods.")] int[]? addFoodIds = null, [Description("From list_baby_meals.")] int[]? addMealIds = null,
        [Description("Only what isn't in list_foods. Say if it's a common allergen.")] NewFoodToLog[]? newFoods = null, int[]? takeOffFoodIds = null, int[]? takeOffMealIds = null, DayMeal? meal = null,
        [Description("For all of it. Leave out to keep them; empty takes them away.")] string? notes = null, [Description("As \"2026-12-27 14:30\" there. Leave out to keep it.")] string? time = null, [Description(Telling.Child)] string? child = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child));
        var now = await api.SittingAsync(id, ct);
        var (foods, meals) = (Sittings.Foods(now), Sittings.Meals(now));
        if ((takeOffFoodIds ?? []).Except(foods).Any() || (takeOffMealIds ?? []).Except(meals).Any()) throw new McpException("That wasn't eaten then. get_sitting says what was. A food that's part of a meal isn't taken off alone.");
        var wanted = new UpdateSittingRequest
        {
            Id = now.Id, Version = now.Version, TimeZone = tell.Zone, Time = tell.At(time) ?? now.Time, MealOfDay = meal is { } m ? (MealOfDay)(int)m : now.MealOfDay,
            FoodIds = { foods.Except(takeOffFoodIds ?? []).Union(addFoodIds ?? []) }, MealIds = { meals.Except(takeOffMealIds ?? []).Union(addMealIds ?? []) },
            NewFoods = { (newFoods ?? []).Select(f => new NewFood { Name = f.Name, Allergen = f.Allergen }) },
        };
        // Said again even when they're kept, so that what's added has them too.
        if (notes is not null || now.HasNotes) wanted.Notes = notes ?? now.Notes;
        tell.Shared((newFoods ?? []).Select(f => f.Name));
        try
        {
            return tell.Of(await api.ChangeAsync(wanted, ct));
        }
        catch (ApiChangedException)
        {
            throw new McpException("Someone else changed it just now. Read it again, then decide.");
        }
    }

    [Rpc("DeleteSitting", "ListBabies")]
    [McpServerTool(Name = "delete_sitting", Title = "Delete what was eaten together", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Deletes everything eaten at one sitting. restore_sitting brings it back.")]
    public async Task<string> Delete([Description(Id)] string id, [Description(Telling.Child)] string? child = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child));
        await api.DeleteSittingAsync(id, ct);
        return tell.Say("Deleted. restore_sitting brings it back.");
    }

    [Rpc("RestoreSitting", "ListBabies")]
    [McpServerTool(Name = "restore_sitting", Title = "Restore what was eaten together", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Brings back a food or a meal that was deleted or taken off, and everything deleted along with it.")]
    public async Task<string> Restore([Description("The one that was deleted, such as food-12 or meal-7.")] string id, [Description(Telling.Child)] string? child = null, CancellationToken ct = default)
    {
        using var whose = tell.Only(await tell.ChildAsync(child));
        return tell.Of(await api.RestoreSittingAsync(id, ct));
    }
}
