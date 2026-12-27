namespace Feeding.Models.Solids;

/// <summary>
/// Junction row linking a Meal to a SolidFood with optional per-component metadata
/// (e.g. a quantity note "approx 2 slices"). One Meal has many MealComponents;
/// each MealComponent references exactly one SolidFood.
/// </summary>
public class MealComponent
{
    public int Id { get; set; }

    public int MealId { get; set; }
    public Meal Meal { get; set; } = null!;

    public int FoodId { get; set; }
    public SolidFood Food { get; set; } = null!;

    /// <summary>Free-text quantity note shown when picking the meal (optional).</summary>
    public string? Notes { get; set; }

    /// <summary>Ordering within the meal — controls the order components are listed in.</summary>
    public int SortOrder { get; set; }
}
