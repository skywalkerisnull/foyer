using Mise.Contracts.Plans.V1;

namespace Mise.Server.Plans;

/// <summary>What names a need, and what's got for it: a meal, an ingredient (its <see cref="ShoppingListBuilder.Key"/>), whether an early part uses it, and a unit.</summary>
public readonly record struct NeedKey(string Entry, string Ingredient, bool Early, string Unit);

/// <summary>What one meal needs of one ingredient, in one unit. What an early part uses is kept apart, as it can be on another list than the rest of its meal.</summary>
/// <param name="Unit">Grams and millilitres for weights and volumes, <see cref="Some"/> when the recipe gives no amount, else as it's written.</param>
/// <param name="Day">The day it's needed.</param>
public readonly record struct ShoppingNeed(string Entry, string Ingredient, bool Early, string Unit, decimal Quantity, DateOnly Day)
{
    public const string Some = "?";

    public NeedKey Key => new(Entry, Ingredient, Early, Unit);

    /// <summary>The amounts of several added up, as they're shown; those without one have none.</summary>
    public static IReadOnlyList<Amount> Amounts(IEnumerable<(string Unit, decimal Quantity)> needs) =>
        ShoppingListBuilder.Sum(needs.Where(n => n.Unit != Some).Select(n => new Amount { Unit = n.Unit, Quantity = (double)n.Quantity }));
}

/// <summary>An item of a list with what it's made up of, and how many packs of its product cover some amounts (0 when it has none, or that can't be said).</summary>
public sealed record BuiltItem(ShoppingItem Item, IReadOnlyList<ShoppingNeed> Needs, Func<IReadOnlyList<Amount>, int> Packs)
{
    public IEnumerable<string> Ingredients => Needs.Select(n => n.Ingredient).Distinct(StringComparer.Ordinal);

    public int PacksFor(IEnumerable<(string Unit, decimal Quantity)> needs)
    {
        var all = needs.ToList();
        return all.Count == 0 ? 0 : Packs(ShoppingNeed.Amounts(all));
    }
}
