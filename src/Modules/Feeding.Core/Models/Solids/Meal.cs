using System.ComponentModel.DataAnnotations;

namespace Feeding.Models.Solids;

/// <summary>
/// A named collection of foods that can be logged as a single tap, e.g. "Sandwich"
/// composed of Bread, Lettuce, Tomato, Butter. Distinct from SolidFoodHierarchy
/// (which models "Bread → Flour → Gluten" taxonomic parent links) because the
/// component foods of a meal are typically unrelated to one another taxonomically.
/// Allergen exposure tracking is preserved by expanding a MealLog into one
/// SolidFoodLog per component when the meal is logged.
/// </summary>
public class Meal : IMadeOnce
{
    public int Id { get; set; }

    /// <summary>Made by whoever records it, before sending. Null for anything today's app recorded.</summary>
    public Guid? ClientId { get; set; }

    [Required, MaxLength(200)]
    public string Name { get; set; } = string.Empty;

    public string? Notes { get; set; }

    /// <summary>User-defined display order within meal pickers.</summary>
    public int SortOrder { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; }
    public DateTime? DeletedAt { get; set; }

    // Navigation
    public ICollection<MealComponent> Components { get; set; } = new List<MealComponent>();
    public ICollection<MealLog> Logs { get; set; } = new List<MealLog>();
}
