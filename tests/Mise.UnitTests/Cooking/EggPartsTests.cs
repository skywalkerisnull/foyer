using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Cooking;

namespace Mise.UnitTests.Cooking;

public class EggPartsTests
{
    private static Ingredient Line(string name, double quantity, string unit = "") => new() { Name = name, Quantity = quantity, Unit = unit };

    [Theory]
    [InlineData("Large egg Yolks", 6, 0, 6)]
    [InlineData("egg yolk", 1, 0, 1)]
    [InlineData("yolks", 2.5, 0, 3)]
    [InlineData("Egg whites", 3, 3, 0)]
    [InlineData("free-range egg whites", 2, 2, 0)]
    [InlineData("eggs", 4, 0, 0)]
    [InlineData("white onion", 1, 0, 0)]
    [InlineData("white eggplant", 1, 0, 0)]
    public void The_other_half_of_each_egg_is_left(string name, double quantity, int yolks, int whites) =>
        Assert.Equal(new EggParts.Left(yolks, whites), EggParts.LeftBy([Line(name, quantity)]));

    [Fact]
    public void Halves_used_in_the_same_cook_cancel_out_and_a_carton_isnt_half_an_egg()
    {
        Assert.Equal(new EggParts.Left(0, 4), EggParts.LeftBy([Line("egg yolks", 6), Line("egg whites", 2)]));
        Assert.Equal(0, EggParts.LeftBy([Line("egg yolks", 3), Line("egg whites", 3)]).Count);
        Assert.Equal(0, EggParts.LeftBy([Line("egg whites", 200, "ml"), new Ingredient { Name = "egg yolk to glaze" }]).Count);
    }

    [Fact]
    public void Recipes_there_are_enough_for_come_first_the_one_using_most_at_the_top()
    {
        LeftoverUse Use(string title, int needs) => new() { Title = title, Needs = needs };
        var left = EggParts.Of(new(0, 6), [Use("Ice cream", 2), Use("Meringue", 8), Use("Souffle", 3), Use("Omelette", 0), Use("Chocolate souffle", 3)]);
        Assert.Equal("egg white", left.Name);
        Assert.Equal(6, left.Count);
        Assert.Equal(["Chocolate souffle", "Souffle", "Ice cream", "Meringue"], left.Uses.Select(u => u.Title));
        Assert.Equal("egg yolk", EggParts.Of(new(2, 0), []).Name);
    }
}
