using Mise.Contracts.Plans.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Products;
using Mise.Server.Recipes;

namespace Mise.Server.Plans;

/// <summary>
/// Combines the week's planned recipes into one list: each recipe scaled to its planned servings,
/// ingredients matched by normalised name (or by the shop product they're linked to), and amounts summed where their
/// units allow.
/// </summary>
public static class ShoppingListBuilder
{
    /// <summary>
    /// A planned meal's recipe; <paramref name="EntryId"/> is the meal it is planned as, named on each item it uses. Only the lines
    /// <paramref name="Picks"/> uses are bought (null: the recipe's defaults; see <see cref="IngredientPicking"/>).
    /// </summary>
    public sealed record PlannedRecipe(string Title, int RecipeServings, int PlannedServings, IReadOnlyList<Ingredient> Ingredients, string EntryId = "",
        Guid? RecipeId = null, IngredientPicks? Picks = null)
    {
        /// <summary>Of its lines (by place), the only ones this list buys; null for all. The rest are on the list of the week their part of the cooking is in.</summary>
        public Func<int, bool>? Buys { get; init; }

        /// <summary>What to multiply its amounts by, when that isn't by servings (a pizza dough goes by area).</summary>
        public decimal? Scale { get; init; }

        /// <summary>The day the meal needs them; a line an early part uses is needed on its own.</summary>
        public DateOnly? On { get; init; }
        public IReadOnlyDictionary<int, DateOnly>? EarlierOn { get; init; }
    }

    // Units that merge: each maps to its family's base unit and the factor to get there.
    private static readonly Dictionary<string, (string Base, decimal Factor)> Convertible = new(StringComparer.OrdinalIgnoreCase)
    {
        ["mg"] = ("g", 0.001m), ["g"] = ("g", 1m), ["kg"] = ("g", 1000m),
        ["ml"] = ("ml", 1m), ["l"] = ("ml", 1000m),
    };

    public static IReadOnlyList<ShoppingItem> Build(IEnumerable<PlannedRecipe> recipes, ProductChooser? products = null, decimal tablespoon = ProductPacks.Australian) =>
        [.. BuildParts(recipes, products, tablespoon).Select(b => b.Item)];

    /// <summary>The list with what each item is made up of, meal by meal, which is how what's got is kept.</summary>
    public static IReadOnlyList<BuiltItem> BuildParts(IEnumerable<PlannedRecipe> recipes, ProductChooser? products = null, decimal tablespoon = ProductPacks.Australian)
    {
        products ??= ProductChooser.None;
        var items = new Dictionary<string, Accumulator>(StringComparer.Ordinal);
        foreach (var recipe in recipes)
        {
            var factor = recipe.Scale ?? (recipe.RecipeServings < 1 ? 1m : (decimal)recipe.PlannedServings / recipe.RecipeServings);
            var used = IngredientPicking.Used(recipe.Ingredients, recipe.Picks).ToHashSet(ReferenceEqualityComparer.Instance);
            for (var place = 0; place < recipe.Ingredients.Count; place++)
            {
                var ingredient = recipe.Ingredients[place];
                if (!used.Contains(ingredient) || recipe.Buys?.Invoke(place) == false) continue;
                var key = Key(ingredient.Name);
                if (key.Length == 0) continue;
                // Lines bought as the same product are one item, whatever the recipes call it; the same ingredient bought as
                // two products is two.
                var product = products.For(recipe.RecipeId, ingredient.Name);
                var group = product is null ? "i:" + key : "p:" + product.Identity;
                if (!items.TryGetValue(group, out var acc))
                {
                    items[group] = acc = new Accumulator(ingredient.Name.Trim(), product);
                }

                // An item keeps its plain key (ticks are stored by it) unless it's only ever a recipe's own choice.
                (product == products.For(null, ingredient.Name) ? acc.Keys : acc.OwnKeys).Add(key);

                acc.Recipes.Add(recipe.Title);
                if (recipe.EarlierOn?.TryGetValue(place, out var early) == true) acc.EarlyOn = acc.EarlyOn is { } first && first < early ? first : early;
                else if (recipe.On is { } on) acc.On = acc.On is { } first && first < on ? first : on;
                Share? share = null;
                if (recipe.EntryId.Length > 0 && !acc.Shares.TryGetValue(recipe.EntryId, out share))
                {
                    acc.Entries.Add(recipe.EntryId);
                    acc.Shares[recipe.EntryId] = share = new Share();
                }

                var need = new ShoppingNeed(recipe.EntryId, key, recipe.EarlierOn?.ContainsKey(place) == true, ShoppingNeed.Some, 0,
                    recipe.EarlierOn?.TryGetValue(place, out var starts) == true ? starts : recipe.On ?? default);
                if (!ingredient.HasQuantity)
                {
                    acc.Add(need);
                    acc.Unquantified = true;
                    if (share is not null) share.Unquantified = true;
                    continue;
                }

                var quantity = (decimal)ingredient.Quantity * factor;
                var unit = ingredient.Unit.Trim().ToLowerInvariant();
                if (Convertible.TryGetValue(unit, out var conversion))
                {
                    unit = conversion.Base;
                    quantity *= conversion.Factor;
                }

                acc.Add(need with { Unit = unit, Quantity = quantity });
                acc.Amounts[unit] = acc.Amounts.GetValueOrDefault(unit) + quantity;
                if (share is not null) share.Amounts[unit] = share.Amounts.GetValueOrDefault(unit) + quantity;
            }
        }

        return items.Values
            .OrderBy(a => a.Key, StringComparer.Ordinal)
            .Select(a =>
            {
                var item = new ShoppingItem { Key = a.Key, Name = a.Name, HasUnquantified = a.Unquantified, Product = Product(a, tablespoon) };
                // Said only when nothing else needs it sooner.
                if (a.EarlyOn is { } early && !(a.On <= early)) item.NeededBy = Weeks.ToText(early);
                item.Amounts.AddRange(a.Amounts.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => Display(kv.Key, kv.Value)));
                item.RecipeTitles.AddRange(a.Recipes.Order(StringComparer.Ordinal));
                item.EntryIds.AddRange(a.Entries);
                item.Shares.AddRange(a.Entries.Select(id =>
                {
                    var share = new ShoppingItemShare { EntryId = id, HasUnquantified = a.Shares[id].Unquantified };
                    share.Amounts.AddRange(a.Shares[id].Amounts.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => Display(kv.Key, kv.Value)));
                    return share;
                }));
                return new BuiltItem(item, [.. a.Needs.Values], amounts => a.Product is { Link: var link } ? ProductPacks.Needed([.. amounts], link.PackQuantity, link.PackUnit, tablespoon) : 0);
            })
            .ToList();
    }

    /// <summary>The matching key for an ingredient name: lower case, single spaces, last word singular.</summary>
    public static string Key(string name)
    {
        var words = name.Trim().ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return "";
        words[^1] = Singular(words[^1]);
        var key = string.Join(' ', words);
        return key.Length > 200 ? key[..200] : key;
    }

    internal static string Singular(string word)
    {
        if (word.Length <= 3 || word.EndsWith("sses", StringComparison.Ordinal)) return word; // molasses, glasses
        if (word.EndsWith("ies", StringComparison.Ordinal)) return word[..^3] + "y";
        if (word.EndsWith("oes", StringComparison.Ordinal)) return word[..^2];
        if (word.EndsWith("iches", StringComparison.Ordinal) && !word.EndsWith("wiches", StringComparison.Ordinal)) return word[..^1]; // quiches, ceviches
        if (word.EndsWith("ches", StringComparison.Ordinal) || word.EndsWith("shes", StringComparison.Ordinal)) return word[..^2];
        if (word.EndsWith('s') && !word.EndsWith("ss", StringComparison.Ordinal) && !word.EndsWith("us", StringComparison.Ordinal))
            return word[..^1];
        return word;
    }

    private static ShoppingProduct? Product(Accumulator a, decimal tablespoon) => a.Product is not { Link: var link } ? null : new ShoppingProduct
    {
        LinkId = link.Id.ToString(),
        Store = (Contracts.Products.V1.Store)link.Store,
        Name = link.Name,
        Url = link.Url,
        Stockcode = link.Stockcode,
        Packs = ProductPacks.Needed([.. a.Amounts.Select(kv => new Amount { Unit = kv.Key, Quantity = (double)kv.Value })], link.PackQuantity, link.PackUnit, tablespoon),
    };

    // A key is a column of 200: what doesn't fit (a long address) is hashed.
    private static string OwnKey(string key, string identity) =>
        $"{(key.Length > 150 ? key[..150] : key)}#{(identity.Length <= 40 ? identity : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(identity)))[..40])}";

    /// <summary>Adds amounts up, one per unit that can't be merged: 1.5 kg and 400 g is 1.9 kg.</summary>
    public static IReadOnlyList<Amount> Sum(IEnumerable<Amount> amounts)
    {
        var totals = new SortedDictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var amount in amounts)
        {
            var (unit, factor) = Convertible.TryGetValue(amount.Unit, out var conversion) ? conversion : (amount.Unit, 1m);
            totals[unit] = totals.GetValueOrDefault(unit) + (decimal)amount.Quantity * factor;
        }

        return [.. totals.Select(t => Display(t.Key, t.Value))];
    }

    // Big base-unit totals read better in the larger unit: 1500 g → 1.5 kg.
    private static Amount Display(string unit, decimal quantity) => unit switch
    {
        "g" when quantity >= 1000 => new Amount { Quantity = (double)Math.Round(quantity / 1000, 3), Unit = "kg" },
        "ml" when quantity >= 1000 => new Amount { Quantity = (double)Math.Round(quantity / 1000, 3), Unit = "l" },
        _ => new Amount { Quantity = (double)Math.Round(quantity, 3), Unit = unit },
    };

    private sealed class Accumulator(string name, ChosenProduct? product)
    {
        public SortedSet<string> Keys { get; } = new(StringComparer.Ordinal);
        /// <summary>Ingredients that are this product only because a recipe says so.</summary>
        public SortedSet<string> OwnKeys { get; } = new(StringComparer.Ordinal);
        public string Key => Keys.Min ?? OwnKey(OwnKeys.Min!, Product!.Identity);
        public string Name { get; } = name;
        public ChosenProduct? Product { get; } = product;
        public bool Unquantified { get; set; }
        /// <summary>The first day an early part uses it, and the first day a meal of its own day does.</summary>
        public DateOnly? EarlyOn { get; set; }
        public DateOnly? On { get; set; }
        public Dictionary<string, decimal> Amounts { get; } = new(StringComparer.Ordinal);
        public HashSet<string> Recipes { get; } = new(StringComparer.Ordinal);
        public List<string> Entries { get; } = [];
        public Dictionary<string, Share> Shares { get; } = new(StringComparer.Ordinal);
        public Dictionary<NeedKey, ShoppingNeed> Needs { get; } = [];

        public void Add(ShoppingNeed need)
        {
            if (need.Entry.Length == 0) return;
            Needs[need.Key] = Needs.TryGetValue(need.Key, out var had) ? had with { Quantity = had.Quantity + need.Quantity, Day = had.Day < need.Day ? had.Day : need.Day } : need;
        }
    }

    /// <summary>One meal's part of an item.</summary>
    private sealed class Share
    {
        public bool Unquantified { get; set; }
        public Dictionary<string, decimal> Amounts { get; } = new(StringComparer.Ordinal);
    }
}
