namespace Feeding.Models.Solids;

/// <summary>
/// A single logging event for a Meal. When created, the MealService expands this
/// into one SolidFoodLog per component (each linked back via SolidFoodLog.MealLogId)
/// so existing per-food allergen and intake queries continue to work without
/// special-casing meals.
/// </summary>
public class MealLog : IMadeOnce, IOfABaby
{
    public int Id { get; set; }
    public int BabyId { get; set; }

    /// <summary>Made by whoever records it, before sending. Null for anything today's app recorded.</summary>
    public Guid? ClientId { get; set; }

    public int MealId { get; set; }
    public Meal Meal { get; set; } = null!;

    /// <summary>The calendar date the meal was given.</summary>
    public DateOnly LogDate { get; set; }

    /// <summary>UTC timestamp of when the user pressed log (audit trail).</summary>
    public DateTime LoggedAt { get; set; } = DateTime.UtcNow;

    public MealType? MealType { get; set; }

    public string? Notes { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; }
    public DateTime? DeletedAt { get; set; }

    /// <summary>The per-component SolidFoodLog rows created when this meal was logged.</summary>
    public ICollection<SolidFoodLog> ComponentLogs { get; set; } = new List<SolidFoodLog>();
}
