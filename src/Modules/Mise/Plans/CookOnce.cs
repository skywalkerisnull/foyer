using System.Security.Cryptography;
using System.Text;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Recipes;

namespace Mise.Server.Plans;

/// <summary>A planned meal, or a dish of one, made from a recipe: what <see cref="CookOnce"/> goes by.</summary>
public sealed record OnceMeal(Guid Id, Guid RecipeId, DateOnly Date, short Slot, DateTimeOffset PlacedAt)
{
    public int Servings { get; init; }
    public int ExtraToFreeze { get; init; }
    /// <summary>What's picked from the recipe's groups, its defaults filled in.</summary>
    public IReadOnlyList<string> Picks { get; init; } = [];
    public bool Weighed { get; init; }
    /// <summary>Cooked, being cooked, or an early part of it is done.</summary>
    public bool Begun { get; init; }
    public bool FreezerCook { get; init; }
    /// <summary>The servings of the leftovers already planned from it.</summary>
    public int LaterServings { get; init; }
    public DateOnly ShoppingWeek { get; init; }
    public bool Shopped { get; init; }
    /// <summary>The day it's cooked, when that's ahead of its own (ADR-0019).</summary>
    public DateOnly? CookedAhead { get; init; }
    public DateOnly CookedOn => CookedAhead ?? Date;
}

/// <summary>Two meals to cook once.</summary>
/// <param name="Freeze">The later is past the days the fridge keeps leftovers, so it's frozen as the first is plated up.</param>
public sealed record OnceOffer(OnceMeal First, OnceMeal Later, bool Freeze)
{
    /// <summary>What the two were when it was read. Any change to what the offer goes by, or says, changes it.</summary>
    public string Etag => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(FormattableString.Invariant($"{Of(First)}|{Of(Later)}|{Freeze}"))))[..16];

    private static string Of(OnceMeal m) => FormattableString.Invariant(
        $"{m.Id},{m.RecipeId},{m.Date:yyyy-MM-dd},{m.Slot},{m.Servings},{m.ExtraToFreeze},{m.LaterServings},{m.ShoppingWeek:yyyy-MM-dd},{string.Join(';', m.Picks)}{(m.CookedAhead is { } on ? $",{on:yyyy-MM-dd}" : "")}");
}

/// <summary>
/// Which meals on the plan could be cooked once: the same recipe planned again within reach (ADR-0013). Pure, and it only ever offers.
/// </summary>
public static class CookOnce
{
    /// <summary>The most one cook makes, as for any.</summary>
    private const int MostServings = 100;

    /// <summary>Whether a recipe can be: one made only in whole batches can't be made for a few more, and a roast needs a weight for each night.</summary>
    public static bool Can(Recipe recipe) => !Batches.Only(recipe) && !Cooking.CookPlanner.NeedsWeight(recipe);

    /// <summary>
    /// The offers among <paramref name="meals"/> from <paramref name="today"/>, by the first meal's date. Each later meal is in one, with the earliest meal whose food the fridge
    /// still <paramref name="keeps"/>, else the earliest within <paramref name="latest"/> days, to freeze. One somebody has said when to cook is never the later. A meal offered as somebody's later one isn't cooked, so nothing is offered from it.
    /// </summary>
    public static IReadOnlyList<OnceOffer> Offers(IEnumerable<OnceMeal> meals, DateOnly today, int keeps, int latest, IReadOnlySet<(Guid First, Guid Later)> declined)
    {
        var offers = new List<OnceOffer>();
        foreach (var same in meals.Where(m => m.Date >= today && Free(m)).GroupBy(m => m.RecipeId))
        {
            List<OnceMeal> inOrder = [.. same.OrderBy(m => m.Date).ThenBy(m => m.Slot).ThenBy(m => m.PlacedAt).ThenBy(m => m.Id)];
            var joined = new HashSet<Guid>();
            // What each would cook if every offer before this one were taken.
            var cooks = inOrder.ToDictionary(m => m.Id, m => m.Servings + m.ExtraToFreeze + m.LaterServings);
            foreach (var later in inOrder.Where(m => m is { ExtraToFreeze: 0, LaterServings: 0, CookedAhead: null }))
            {
                var firsts = inOrder.Where(m => !joined.Contains(m.Id) && !declined.Contains((m.Id, later.Id)) && cooks[m.Id] + later.Servings <= MostServings && Serves(m, later, latest)).ToList();
                if ((firsts.Find(m => !LeftoversRules.PastFridge(m.CookedOn, later.Date, keeps)) ?? firsts.FirstOrDefault()) is not { } first) continue;
                offers.Add(new OnceOffer(first, later, LeftoversRules.PastFridge(first.CookedOn, later.Date, keeps)));
                joined.Add(later.Id);
                cooks[first.Id] += later.Servings;
            }
        }

        return [.. offers.OrderBy(o => o.First.Date).ThenBy(o => o.First.Slot).ThenBy(o => o.Later.Date).ThenBy(o => o.Later.Slot)];
    }

    /// <summary>Not begun, no weight of its own, and somebody's dinner.</summary>
    private static bool Free(OnceMeal m) => m is { Begun: false, Weighed: false, FreezerCook: false, Servings: > 0 };

    /// <summary>Whether what's cooked for <paramref name="first"/> can be <paramref name="later"/>'s too.</summary>
    private static bool Serves(OnceMeal first, OnceMeal later, int latest) =>
        later.Date > first.Date && later.Date.DayNumber - first.CookedOn.DayNumber <= latest
        && first.Picks.SequenceEqual(later.Picks, StringComparer.OrdinalIgnoreCase)
        // Between two lists, neither may be done: one has bought for it already, or can't buy for both.
        && (first.ShoppingWeek == later.ShoppingWeek || !(first.Shopped || later.Shopped));
}
