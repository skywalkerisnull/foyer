using Feeding.Models.Solids;
using Feeding.Services;

namespace Feeding.Module.Tests.Rules;

public class FoodRulesTests
{
    private static readonly DateOnly Today = new(2026, 12, 27);
    private static readonly FoodClassification Allergen = new() { Id = 1, Name = "Allergen", DefaultFrequencyDays = 7 };
    private static readonly FoodClassification Dairy = new() { Id = 2, Name = "Dairy", DefaultFrequencyDays = 3 };
    private static readonly FoodClassification Once = new() { Id = 3, Name = "Once", DefaultFrequencyDays = 0 };

    private static SolidFood Food(int id, int? every = null, params FoodClassification[] kinds) => new() { Id = id, Name = $"Food {id}", DefaultFrequencyDays = every, Classifications = [.. kinds] };

    private static void Link(SolidFood parent, SolidFood child)
    {
        var link = new SolidFoodHierarchy { ParentId = parent.Id, ChildId = child.Id };
        parent.HierarchyAsParent.Add(link);
        child.HierarchyAsChild.Add(link);
    }

    [Fact]
    public void How_often_is_its_own_then_the_least_of_its_kinds()
    {
        Assert.Equal(10, FoodRules.EveryDays(Food(1, 10, Allergen)));
        Assert.Equal(3, FoodRules.EveryDays(Food(1, null, Allergen, Dairy, Once)));
        Assert.Equal(0, FoodRules.EveryDays(Food(1, null, Once)));
        Assert.Null(FoodRules.EveryDays(Food(1)));
    }

    [Fact]
    public void A_group_is_an_allergen_with_none_above_it_and_everything_below()
    {
        var (milk, yoghurt, porridge, oats) = (Food(1, null, Allergen), Food(2, null, Allergen), Food(3), Food(4));
        Link(milk, yoghurt);
        Link(yoghurt, porridge);
        Link(oats, porridge);
        var group = Assert.Single(FoodRules.Groups([milk, yoghurt, porridge, oats], []));
        Assert.Equal((1, "1,2,3"), (group.Top.Id, string.Join(',', group.Foods.Select(f => f.Id).Order())));
    }

    [Fact]
    public void A_loop_ends_and_none_of_it_is_lost()
    {
        // Each is the other's parent, so neither is on top.
        var (egg, omelette) = (Food(1, null, Allergen), Food(2, null, Allergen));
        Link(egg, omelette);
        Link(omelette, egg);
        Assert.Equal([1, 2], Assert.Single(FoodRules.Groups([egg, omelette], [])).Foods.Select(f => f.Id).Order());
    }

    [Theory]
    [InlineData("Scrambled eggs", null, true)]
    [InlineData("Scrambled eggs", 1, false)] // Said already: made from egg.
    [InlineData("Eggs with cheese", 2, false)] // Or from an omelette.
    [InlineData("Scrambled eggs", 3, true)] // Milk says nothing of the egg.
    [InlineData("Eggplant", null, false)]
    [InlineData("Egg-free pancakes", null, false)]
    public void A_name_says_what_nobody_else_has(string name, int? from, bool asked)
    {
        var (egg, omelette, milk) = (Food(1, null, Allergen), Food(2), Food(3));
        (egg.Name, omelette.Name, milk.Name) = ("Egg", "Omelette", "Milk");
        Link(egg, omelette);
        Assert.Equal(asked ? ["Egg"] : [], FoodRules.OnlyNamedIn(name, from is { } id ? [id] : [], [egg, omelette, milk], new HashSet<int> { 1, 2 }).Select(f => f.Name));
    }

    [Theory]
    [InlineData(null, 7, FoodState.NotYet)]
    [InlineData(0, 7, FoodState.Fine)]
    [InlineData(4, 7, FoodState.Fine)]
    [InlineData(5, 7, FoodState.DueSoon)]
    [InlineData(6, 7, FoodState.DueSoon)]
    [InlineData(7, 7, FoodState.Due)]
    [InlineData(8, 7, FoodState.Overdue)]
    [InlineData(400, null, FoodState.Fine)]
    [InlineData(400, 0, FoodState.Fine)]
    // Given tomorrow, by a clock that's wrong.
    [InlineData(-1, 7, FoodState.Fine)]
    // Every day: given yesterday is due today, and given today isn't due until tomorrow.
    [InlineData(1, 1, FoodState.Due)]
    [InlineData(0, 1, FoodState.Fine)]
    public void When_its_due(int? daysAgo, int? every, FoodState state)
    {
        var last = daysAgo is { } ago ? Today.AddDays(-ago) : (DateOnly?)null;
        Assert.Equal(state, FoodRules.State(last, every, Today, reacted: false));
        Assert.Equal(FoodState.Reacted, FoodRules.State(last, every, Today, reacted: true));
    }

    [Theory]
    [InlineData(1)] // the allergen itself
    [InlineData(2)] // something made from it
    [InlineData(4)] // what it's a kind of
    public void A_reaction_to_any_of_it_is_a_reaction_to_the_group(int suspected)
    {
        var (peanut, butter, egg, nuts) = (Food(1, null, Allergen), Food(2), Food(3, null, Allergen), Food(4));
        Link(peanut, butter);
        Link(nuts, peanut);
        var groups = FoodRules.Groups([peanut, butter, egg, nuts], [suspected]).ToDictionary(g => g.Top.Id, g => g.Reacted);
        Assert.Equal((true, false), (groups[1], groups[3]));
    }

    [Fact]
    public void And_to_everything_made_from_it_but_not_to_what_its_made_from()
    {
        var (wheat, bread, toast) = (Food(1), Food(2), Food(3));
        Link(wheat, bread);
        Link(bread, toast);
        Assert.Equal([2, 3], FoodRules.Reacted([wheat, bread, toast], [2]).Order());
    }

    [Fact]
    public void A_reaction_to_egg_isnt_one_to_the_milk_its_cooked_with()
    {
        var (egg, milk, omelette) = (Food(1, null, Allergen), Food(2, null, Allergen), Food(3));
        Link(egg, omelette);
        Link(milk, omelette);
        var groups = FoodRules.Groups([egg, milk, omelette], [1]).ToDictionary(g => g.Top.Id, g => g.Reacted);
        Assert.Equal((true, false), (groups[1], groups[2]));
        // To the omelette, it could be either.
        Assert.All(FoodRules.Groups([egg, milk, omelette], [3]), g => Assert.True(g.Reacted));
    }
}
