namespace Feeding.Models.Solids;

public class FoodPlan : IMadeOnce, IOfABaby
{
    public int Id { get; set; }
    public int BabyId { get; set; }

    /// <summary>Made by whoever records it, before sending. Null for anything today's app recorded.</summary>
    public Guid? ClientId { get; set; }

    /// <summary>The planned food/ingredient. Exactly one of <see cref="FoodId"/> / <see cref="MealId"/> is set.</summary>
    public int? FoodId { get; set; }

    /// <summary>The planned meal (a named set of foods). Mutually exclusive with <see cref="FoodId"/>.</summary>
    public int? MealId { get; set; }

    /// <summary>The date this is planned to be given.</summary>
    public DateOnly PlanDate { get; set; }

    public MealType MealType { get; set; }

    public string? Notes { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;
    public DateTime? DeletedAt { get; set; }

    // Navigation
    public SolidFood? Food { get; set; }
    public Meal? Meal { get; set; }

    /// <summary>Display name regardless of whether the slot holds a food or a meal.</summary>
    public string DisplayName => Meal?.Name ?? Food?.Name ?? "—";
}
