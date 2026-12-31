using Mise.Contracts.Recipes.V1;
using Mise.Server.Plans;

namespace Mise.UnitTests.Plans;

/// <summary>Which meals are offered to be cooked once (ADR-0013). The home keeps leftovers 3 days in the fridge and plans them up to 6 on.</summary>
public class CookOnceTests
{
    private static readonly DateOnly Monday = new(2030, 6, 3);
    private static readonly Guid Curry = Guid.NewGuid();
    private static readonly HashSet<(Guid, Guid)> NoneDeclined = [];

    /// <summary>A dinner of the recipe, <paramref name="day"/> days after Monday.</summary>
    private static OnceMeal Meal(int day, int servings = 4, Guid? recipe = null) =>
        new(Guid.NewGuid(), recipe ?? Curry, Monday.AddDays(day), 4, DateTimeOffset.UnixEpoch) { Servings = servings, ShoppingWeek = Monday };

    private static IReadOnlyList<OnceOffer> Offers(params OnceMeal[] meals) => CookOnce.Offers(meals, Monday, keeps: 3, latest: 6, NoneDeclined);

    private static void NotOffered(OnceMeal first, OnceMeal later) => Assert.Empty(Offers(first, later));

    [Theory]
    [InlineData(1, false)]
    [InlineData(3, false)]
    [InlineData(4, true)]
    [InlineData(6, true)]
    public void The_same_recipe_again_within_reach_is_offered_and_frozen_past_the_fridge(int later, bool freeze)
    {
        var (first, second) = (Meal(0), Meal(later));
        Assert.Equal(new OnceOffer(first, second, freeze), Assert.Single(Offers(second, first)));
    }

    [Fact]
    public void Not_the_same_day_nor_too_far_on_nor_another_recipe_nor_the_past()
    {
        NotOffered(Meal(0), Meal(0) with { Slot = 2 });
        NotOffered(Meal(0), Meal(7));
        NotOffered(Meal(0), Meal(1, recipe: Guid.NewGuid()));
        NotOffered(Meal(-1), Meal(1));
    }

    [Fact]
    public void Leftovers_kept_to_the_fridge_are_never_offered_to_freeze() =>
        Assert.Empty(CookOnce.Offers([Meal(0), Meal(4)], Monday, keeps: 3, latest: 3, NoneDeclined));

    [Fact]
    public void One_cook_has_to_serve_both()
    {
        NotOffered(Meal(0) with { Picks = ["peas"] }, Meal(1) with { Picks = ["corn"] });
        NotOffered(Meal(0) with { Weighed = true }, Meal(1));
        NotOffered(Meal(0), Meal(1) with { Weighed = true });
        NotOffered(Meal(0, 60), Meal(1, 41));
        NotOffered(Meal(0), Meal(1, 0));
        // Who's eating may differ: it's cooked for each night's own.
        Assert.Single(Offers(Meal(0, 2) with { Picks = ["Peas"] }, Meal(1, 7) with { Picks = ["peas"] }));
    }

    [Fact]
    public void Nothing_is_offered_once_either_is_begun_or_is_for_the_freezer()
    {
        NotOffered(Meal(0) with { Begun = true }, Meal(1));
        NotOffered(Meal(0), Meal(1) with { Begun = true });
        NotOffered(Meal(0) with { FreezerCook = true }, Meal(1));
    }

    [Fact]
    public void A_later_meal_others_are_counting_on_stays_a_cook()
    {
        NotOffered(Meal(0), Meal(1) with { ExtraToFreeze = 2 });
        NotOffered(Meal(0), Meal(1) with { LaterServings = 3 });
        // The first may have both.
        Assert.Single(Offers(Meal(0) with { ExtraToFreeze = 2, LaterServings = 3 }, Meal(1)));
    }

    [Fact]
    public void Between_two_lists_only_while_neither_is_shopped()
    {
        var (first, later) = (Meal(4), Meal(5) with { ShoppingWeek = Monday.AddDays(7) });
        Assert.Single(Offers(first, later));
        NotOffered(first with { Shopped = true }, later);
        NotOffered(first, later with { Shopped = true });
        // On one list both were bought for together, so there's still one cook to save.
        Assert.Single(Offers(first with { Shopped = true }, Meal(5) with { Shopped = true }));
    }

    [Fact]
    public void Three_nights_are_one_cook_with_the_last_frozen()
    {
        var (mon, wed, fri) = (Meal(0), Meal(2), Meal(4));
        Assert.Equal([new OnceOffer(mon, wed, false), new OnceOffer(mon, fri, true)], Offers(mon, wed, fri));
    }

    [Fact]
    public void All_of_a_cooks_nights_together_are_no_more_than_a_cook_makes()
    {
        var (mon, tue, wed) = (Meal(0, 40), Meal(1, 40), Meal(2, 40));
        Assert.Equal([new OnceOffer(mon, tue, false)], Offers(mon, tue, wed));
    }

    [Fact]
    public void A_declined_pair_isnt_offered_again_but_another_is()
    {
        var (mon, wed, fri) = (Meal(0), Meal(2), Meal(4));
        var offers = CookOnce.Offers([mon, wed, fri], Monday, 3, 6, new HashSet<(Guid, Guid)> { (mon.Id, wed.Id) });
        Assert.Equal([new OnceOffer(wed, fri, false)], offers);
    }

    [Fact]
    public void The_etag_changes_with_either_meal()
    {
        var offer = new OnceOffer(Meal(0), Meal(2), false);
        Assert.Equal(offer.Etag, (offer with { }).Etag);
        Assert.NotEqual(offer.Etag, (offer with { Later = offer.Later with { Servings = 5 } }).Etag);
        Assert.NotEqual(offer.Etag, (offer with { First = offer.First with { ExtraToFreeze = 1 } }).Etag);
        Assert.NotEqual(offer.Etag, (offer with { Freeze = true }).Etag);
    }

    [Fact]
    public void A_recipe_in_whole_batches_or_by_weight_cant_be()
    {
        Assert.True(CookOnce.Can(new Recipe { Title = "Curry", Servings = 4 }));
        Assert.False(CookOnce.Can(new Recipe { Title = "Loaf", Servings = 8, ShownAmounts = RecipeAmounts.Batches }));
        Assert.False(CookOnce.Can(new Recipe { Title = "Roast", Servings = 6, RoastProfileId = Guid.NewGuid().ToString() }));
    }
}
