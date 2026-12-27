namespace Feeding.Models.Solids;

public class SolidFood : IMadeOnce
{
    public int Id { get; set; }

    /// <summary>Made by whoever records it, before sending. Null for anything today's app recorded.</summary>
    public Guid? ClientId { get; set; }
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Taxonomy tier — Ingredient (raw, allergen unit) vs Food (derived consumable).
    /// Meals live in their own table. See <see cref="FoodTier"/>.
    /// Defaults to Food; the AddFoodTier migration backfills roots to Ingredient.
    /// </summary>
    public FoodTier Tier { get; set; } = FoodTier.Food;

    /// <summary>
    /// How often (in days) this food should be given. Null = inherit from classification.
    /// 0 = introduce once only.
    /// </summary>
    public int? DefaultFrequencyDays { get; set; }

    /// <summary>User-defined display order within the grid.</summary>
    public int SortOrder { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;
    public DateTime? DeletedAt { get; set; }

    // Navigation
    public ICollection<FoodClassification> Classifications { get; set; } = new List<FoodClassification>();
    public ICollection<SolidFoodLog> Logs { get; set; } = new List<SolidFoodLog>();

    /// <summary>Hierarchy links where this food is the parent (i.e. its children).</summary>
    public ICollection<SolidFoodHierarchy> HierarchyAsParent { get; set; } = new List<SolidFoodHierarchy>();
    /// <summary>Hierarchy links where this food is the child (i.e. its parents).</summary>
    public ICollection<SolidFoodHierarchy> HierarchyAsChild { get; set; } = new List<SolidFoodHierarchy>();
}
