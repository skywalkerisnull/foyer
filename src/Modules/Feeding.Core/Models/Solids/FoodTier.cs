namespace Feeding.Models.Solids;

/// <summary>
/// Three-tier taxonomy for the catalog:
///   Ingredient → Food → Meal
/// e.g. Wheat (Ingredient) → Pasta (Food) → "Meatballs and pasta" (Meal).
///
/// Stored on <see cref="SolidFood"/>; meals live in their own table.
/// The dashboard "Recent introduced" tile surfaces ingredient milestones only —
/// foods and meals attribute the introduction back to their root ingredients.
/// </summary>
public enum FoodTier
{
    /// <summary>A processed / derived consumable made from 1+ ingredients (default).</summary>
    Food,
    /// <summary>A raw allergen / nutrient unit — the thing that "gets introduced".</summary>
    Ingredient,
}
