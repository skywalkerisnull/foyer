using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Data;
using Mise.Server.Products;

namespace Mise.Server.Cooking;

/// <summary>
/// The half of the egg a cook doesn't use: 6 yolks leave 6 whites, less any whites used too. Whole eggs leave nothing, and
/// whites from a carton (an amount with a unit) aren't half of anything.
/// </summary>
public static partial class EggParts
{
    /// <summary>The most recipes offered to use them up.</summary>
    public const int MaxUses = 5;

    /// <summary>Yolks and whites left over. One of them is always 0.</summary>
    public readonly record struct Left(int Yolks, int Whites)
    {
        public int Count => Math.Max(Yolks, Whites);
    }

    public static Left LeftBy(IEnumerable<Ingredient> ingredients) =>
        LeftBy(ingredients.Select(i => (i.Name, i.Unit, (decimal)i.Quantity)));

    private static Left LeftBy(IEnumerable<(string Name, string Unit, decimal Quantity)> lines)
    {
        decimal yolks = 0, whites = 0;
        foreach (var (name, unit, quantity) in lines)
        {
            if (quantity <= 0 || !string.IsNullOrWhiteSpace(unit)) continue;
            var plain = IngredientNames.Plain(name);
            if (Yolk().IsMatch(plain)) yolks += quantity;
            else if (White().IsMatch(plain)) whites += quantity;
        }

        // Half a yolk still means cracking an egg.
        var spare = (int)Math.Ceiling(yolks) - (int)Math.Ceiling(whites);
        return new(Math.Max(-spare, 0), Math.Max(spare, 0));
    }

    /// <summary>What's left over from <paramref name="cooked"/>'s ingredients, with the family's recipes that use it. Null when nothing is.</summary>
    public static async Task<Leftover?> LeftoverAsync(MiseDbContext db, IEnumerable<Ingredient> cooked, IReadOnlyCollection<Guid> cooking, CancellationToken ct)
    {
        var left = LeftBy(cooked);
        if (left.Count == 0) return null;
        var recipes = await db.Recipes.AsNoTracking()
            .Where(r => !cooking.Contains(r.Id) && r.Ingredients.Any(i => EF.Functions.ILike(i.Name, "%yolk%") || EF.Functions.ILike(i.Name, "%white%")))
            .Select(r => new { r.Id, r.Title, Lines = r.Ingredients.Where(i => i.PickGroup == "" || i.PickedByDefault).Select(i => new { i.Name, i.Unit, i.Quantity }).ToList() })
            .ToListAsync(ct);
        var uses = recipes.Select(r =>
        {
            // What a recipe uses up is what it would otherwise leave the other half of.
            var spare = LeftBy(r.Lines.Select(l => (l.Name, l.Unit, (decimal)(l.Quantity ?? 0))));
            return new LeftoverUse { RecipeId = r.Id.ToString(), Title = r.Title, Needs = left.Whites > 0 ? spare.Yolks : spare.Whites };
        });
        return Of(left, uses);
    }

    /// <summary>The leftover with its uses in order: those there's enough for first, the one using most of them at the top.</summary>
    public static Leftover Of(Left left, IEnumerable<LeftoverUse> uses)
    {
        var leftover = new Leftover { Name = left.Whites > 0 ? "egg white" : "egg yolk", Count = left.Count };
        leftover.Uses.AddRange(uses.Where(u => u.Needs > 0)
            .OrderBy(u => u.Needs > left.Count).ThenBy(u => Math.Abs(left.Count - u.Needs)).ThenBy(u => u.Title, StringComparer.OrdinalIgnoreCase)
            .Take(MaxUses));
        return leftover;
    }

    [GeneratedRegex(@"(?:^|\s)yolks?$|^yolks? (?:of|from) ", RegexOptions.CultureInvariant)]
    private static partial Regex Yolk();

    [GeneratedRegex(@"\begg whites?$|^whites? (?:of|from) .*\beggs?$", RegexOptions.CultureInvariant)]
    private static partial Regex White();
}
