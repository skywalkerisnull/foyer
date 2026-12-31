using Mise.Contracts.Plans.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server;
using Mise.Server.Cooking;
using Mise.Server.Data;
using Mise.Server.Plans;
using Mise.Server.Recipes;

namespace Mise.UnitTests.Plans;

/// <summary>Pizza as a meal (ADR-0016): amounts by area, how many are eaten and left, and what's bought.</summary>
public class PizzaTests
{
    private static readonly DateOnly Saturday = new(2026, 12, 19);

    [Theory]
    [InlineData(4, 300, 4, 300, 1)]
    [InlineData(6, 300, 4, 300, 1.5)]
    [InlineData(4, 250, 4, 300, 0.694444)] // 62500 / 90000
    [InlineData(1, 300, 3, 250, 0.48)]
    [InlineData(5, 300, 0, 0, 1)] // doesn't say what it makes: once, as written
    public void Dough_goes_by_area(int made, int size, int bases, int baseMm, double scale) => Assert.Equal(scale, PizzaAmounts.DoughScale(made, size, bases, baseMm), 6);

    [Fact]
    public void Toppings_go_by_the_same_area_and_how_many()
    {
        var big = PizzaAmounts.Toppings([IngredientParser.Parse("80 g tomato passata"), IngredientParser.Parse("basil")], 300, 450, 2).ToList();
        Assert.Equal(360, big[0].Quantity);
        Assert.False(big[1].HasQuantity);
    }

    [Theory]
    [InlineData(4, 6, 300, 4)]
    [InlineData(4, 3, 300, 3)] // never more than are made
    [InlineData(0, 4, 300, 0)]
    [InlineData(4, 12, 200, 9)] // smaller ones: 4 x 9/4
    [InlineData(3, 6, 330, 3)] // 2.48, rounded up
    public void That_night_starts_from_who_is_eating(int servings, int made, int size, int eaten) => Assert.Equal(eaten, PizzaAmounts.Tonight(servings, made, size, 300));

    [Theory]
    [InlineData(300, false, "30 cm (12\")")]
    [InlineData(230, true, "9\" (23 cm)")]
    [InlineData(254, false, "25.5 cm (10\")")]
    public void A_size_is_said_both_ways(int mm, bool inches, string said) => Assert.Equal(said, PizzaSize.Both(mm, inches));

    [Theory]
    [InlineData("30", false, 300)]
    [InlineData("25.5 cm", false, 255)]
    [InlineData("12", true, 305)]
    [InlineData("9\"", true, 229)]
    [InlineData("5", false, null)]
    [InlineData("big", false, null)]
    [InlineData("", false, null)]
    public void A_typed_size_is_in_the_homes_own_measure(string typed, bool inches, int? mm) => Assert.Equal(mm, PizzaSize.Parse(typed, inches));

    [Fact]
    public void A_typed_size_that_reads_as_one_in_use_is_that_one()
    {
        Assert.Equal(300, PizzaSize.Parse("12", true, 300));
        Assert.Equal(230, PizzaSize.Parse("9", true, 230, 300));
        Assert.Equal(279, PizzaSize.Parse("11", true, 0, 300));
    }

    private static MealEntryEntity Meal(int? tonight, params (string Name, int Count, string[] Toppings)[] pizzas) => new()
    {
        Id = Guid.CreateVersion7(), Date = Saturday, Title = "Pizza", CreatedBy = "x", PizzaMm = 300, PizzasTonight = tonight, Recipe = new RecipeEntity { Title = "Slow dough", Bases = 4, BaseMm = 300 },
        Pizzas = [.. pizzas.Select((p, n) => PizzaRules.ToEntity(p.Name, p.Count, p.Toppings.Select(IngredientParser.Parse), 0, 300, n, default))],
    };

    private static LeftoversUse Later(params (string Name, int Count)[] pizzas) => new() { Date = "2026-12-22", Pizzas = { pizzas.Select(p => new LeftoverPizza { Name = p.Name, Count = p.Count }) } };

    [Fact]
    public void Six_made_with_four_eaten_leaves_two_to_plan()
    {
        var meal = Meal(null, ("Ham", 4, ["60 g ham"]), ("Plain", 2, []));
        var now = PizzaRules.ToContract(meal, 4, [], 300, false)!;
        Assert.Equal((6, 4, 0, 2, 0), (now.Made, now.EatenTonight, now.PlannedLater, now.Spare, now.Short));
        Assert.False(now.HasTonight);

        var planned = PizzaRules.ToContract(meal, 4, [Later(("ham", 2))], 300, false)!;
        Assert.Equal((2, 0, 0), (planned.PlannedLater, planned.Spare, planned.Short));
        Assert.Equal([2, 2], planned.Pizzas.Select(p => p.Left));
    }

    [Fact]
    public void Making_fewer_than_are_planned_says_how_many_short()
    {
        var short_ = PizzaRules.ToContract(Meal(4, ("Ham", 4, [])), 4, [Later(("", 2))], 300, false)!;
        Assert.Equal((4, 4, 2, 0, 2), (short_.Made, short_.EatenTonight, short_.PlannedLater, short_.Spare, short_.Short));
    }

    [Fact]
    public void Leftovers_are_no_more_than_are_left()
    {
        var meal = PizzaRules.ToContract(Meal(4, ("Ham", 1, []), ("Plain", 5, [])), 4, [], 300, false)!;
        LeftoverPizza Of(string name, int count) => new() { Name = name, Count = count };
        Assert.Null(PizzaRules.LeftoversProblem([Of("HAM ", 1), Of("Plain", 1)], meal));
        Assert.Null(PizzaRules.LeftoversProblem([], meal));
        Assert.Equal("Only 2 pizzas left over.", PizzaRules.LeftoversProblem([Of("", 3)], meal));
        Assert.Equal("Only 1 of Ham left.", PizzaRules.LeftoversProblem([Of("Ham", 2)], meal));
        Assert.Equal("There's no Fish pizza that night.", PizzaRules.LeftoversProblem([Of("Fish", 1)], meal));
        Assert.StartsWith("There's no pizza left over", PizzaRules.LeftoversProblem([Of("", 1)], PizzaRules.ToContract(Meal(4, ("Ham", 4, [])), 4, [], 300, false)!), StringComparison.Ordinal);
    }

    [Fact]
    public void What_is_wrong_is_said()
    {
        static MealPizza With(int size, int? tonight, params (string Name, int Count)[] pizzas)
        {
            var meal = new MealPizza { SizeMm = size, Pizzas = { pizzas.Select(p => new Contracts.Plans.V1.Pizza { Name = p.Name, Count = p.Count }) } };
            if (tonight is { } n) meal.Tonight = n;
            return meal;
        }

        Assert.Null(PizzaRules.Problem(With(0, 2, ("Ham", 2), ("Plain", 1))));
        Assert.Equal("Add at least one pizza.", PizzaRules.Problem(With(300, null)));
        Assert.Equal(PizzaRules.SizeProblem, PizzaRules.Problem(With(50, null, ("Ham", 1))));
        Assert.Equal("Give each pizza a name.", PizzaRules.Problem(With(300, null, (" ", 1))));
        Assert.Equal("Ham is there twice. Make more of it, or give one another name.", PizzaRules.Problem(With(300, null, ("Ham", 1), ("ham", 1))));
        Assert.Equal("You can't eat 3 that night when 2 pizzas are made.", PizzaRules.Problem(With(300, 3, ("Ham", 2))));
    }

    [Fact]
    public void Dough_and_toppings_are_bought_for_the_number_made_and_only_once()
    {
        var meal = Guid.CreateVersion7();
        var later = new ShoppingCandidate(Guid.CreateVersion7(), MealKind.Leftovers, MealEntryStatus.Planned, Saturday, meal, 4, 0);
        // Nobody home, and leftovers planned: neither changes what's bought.
        var toBuy = ShoppingSources.ServingsToBuy(Saturday, [new(meal, MealKind.Recipe, MealEntryStatus.Planned, Saturday, null, 0, 2, Pizza: true), later]);
        Assert.Equal(1, toBuy[meal]);

        var pizzas = Meal(4, ("Ham", 4, ["100 g mozzarella", "60 g ham"]), ("Three cheese", 2, ["50 g mozzarella"])).Pizzas;
        var list = ShoppingListBuilder.Build(
        [
            new("Slow dough", 4, toBuy[meal], [IngredientParser.Parse("600 g bread flour")], meal.ToString())
                { Scale = (decimal)PizzaAmounts.DoughScale(6, 300, 4, 300), On = Saturday, EarlierOn = new Dictionary<int, DateOnly> { [0] = Saturday.AddDays(-3) } },
            new("Pizza", 1, 1, [.. pizzas.SelectMany(p => PizzaAmounts.Toppings(PizzaRules.ToToppings(p), p.WrittenMm, 300, p.Count))], meal.ToString()) { On = Saturday },
        ]);
        Assert.Equal(["bread flour:900g:2026-12-16", "ham:240g:", "mozzarella:500g:"], list.Select(i => $"{i.Key}:{i.Amounts.Single().Quantity}{i.Amounts.Single().Unit}:{i.NeededBy}"));
    }

    [Fact]
    public void Starter_pizzas_are_whole_ones()
    {
        Assert.Equal(StarterPizzas.All.Count, StarterPizzas.All.Select(s => PizzaRules.Key(s.Pizza.Name)).Distinct().Count());
        Assert.All(StarterPizzas.All, s =>
        {
            Assert.Null(PizzaRules.Problem(s.Pizza.Name, s.Pizza.Toppings, s.Pizza.WrittenMm));
            Assert.All(s.Pizza.Toppings, t => Assert.True(t.HasQuantity, t.OriginalText));
        });
    }
}
