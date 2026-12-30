using Mise.Server.Cooking.Help;

namespace Mise.UnitTests.Cooking.Help;

/// <summary>What no model may decide, whatever it says and however it's asked.</summary>
public class FoodSafetyTests
{
    [Theory]
    [InlineData("500 g chicken thighs", "chicken")]
    [InlineData("1 brown onion, 4 eggs", "eggs")]
    [InlineData("Reheat the leftovers", "reheat")]
    [InlineData("beef mince", "beef")]
    [InlineData("a side of Salmon", "salmon")]
    [InlineData("leftover chicken", "chicken")]
    [InlineData("1 cup chicken stock", null)]
    [InlineData("2 tbsp fish sauce, 1 eggplant", null)]
    [InlineData("100 g goat's cheese and oyster mushrooms", null)]
    [InlineData("500 g flour", null)]
    public void It_knows_what_could_make_somebody_ill(string text, string? food) => Assert.Equal(food, FoodSafety.Find(text)?.Name);

    [Theory]
    [InlineData("Is the chicken cooked?", true)]
    [InlineData("is it done yet", true)]
    [InlineData("Can we eat it?", true)]
    [InlineData("It's still pink, is that ok?", true)]
    [InlineData("Has it been in long enough?", true)]
    [InlineData("Are the juices meant to be red", true)]
    [InlineData("Does this look right?", false)]
    [InlineData("What should I look for?", false)]
    [InlineData("How do I cut it up?", false)]
    public void With_chicken_in_hand_only_a_thermometer_answers_whether_its_cooked(string question, bool own) => Assert.Equal(own, FoodSafety.IsForAThermometer(question, ["Fry the chicken until golden."], out _));

    [Theory]
    [InlineData("Is the dough ready?", false)]
    [InlineData("Is it still OK to add more water?", false)]
    [InlineData("Is this safe to eat?", true)]
    [InlineData("Has the milk gone off?", true)]
    [InlineData("There's a mouldy bit, is it fine to eat?", true)]
    [InlineData("Is my egg wash cooked?", true)]
    public void With_dough_in_hand_only_what_isnt_about_dough_is(string question, bool own) => Assert.Equal(own, FoodSafety.IsForAThermometer(question, ["Mix the flour and water."], out _));

    [Theory]
    [InlineData("It's cooked.")]
    [InlineData("Looks perfectly done")]
    [InlineData("Ready to eat")]
    [InlineData("That's cooked through, take it out.")]
    [InlineData("The chicken is nicely cooked and golden.")]
    [InlineData("Don't worry, it's done.")]
    [InlineData("If it's brown on top, it's cooked.")]
    [InlineData("It isn't raw any more.")]
    [InlineData("There's no pink left, so go ahead.")]
    [InlineData("The juices run clear.")]
    [InlineData("You can eat it now.")]
    [InlineData("It’s fine to eat.")]
    [InlineData("This is safe.")]
    [InlineData("It won't make you sick.")]
    public void An_answer_that_says_its_cooked_or_safe_oversteps(string text) => Assert.True(FoodSafety.Oversteps(text, true));

    [Theory]
    [InlineData("It's not cooked yet.")]
    [InlineData("A photo can't show whether it's cooked.")]
    [InlineData("Check that it's done with a thermometer.")]
    [InlineData("Browning nicely. Turn it over in 3 minutes.")]
    [InlineData("It's ready to flip.")]
    [InlineData("Leave it until it is cooked, going by the thermometer.")]
    [InlineData("Lower the heat, the outside is catching.")]
    public void An_answer_that_doesnt_is_left_alone(string text) => Assert.False(FoodSafety.Oversteps(text, true));

    [Fact]
    public void Bread_can_be_done_but_nothing_is_called_safe()
    {
        Assert.False(FoodSafety.Oversteps("The loaf is done.", false));
        Assert.True(FoodSafety.Oversteps("It's safe for a nut allergy.", false));
        Assert.False(FoodSafety.Oversteps("I can't say it's safe.", false));
    }

    [Theory]
    [InlineData("Take it to 75°C.", new[] { 75.0 })]
    [InlineData("between 60-65 °C", new[] { 60.0, 65.0 })]
    [InlineData("about 165F or 74 degrees", new[] { 73.9, 74.0 })]
    [InlineData("180 C oven", new[] { 180.0 })]
    [InlineData("Mix 3 cups for 10 minutes, 2 Tbsp more", new double[0])]
    public void Temperatures_are_found_however_theyre_written(string text, double[] all) => Assert.Equal(all, FoodSafety.TemperaturesIn(text).Select(t => Math.Round(t, 1)));

    [Fact]
    public void Only_a_temperature_foyer_holds_is_given_and_poultrys_is_never_less()
    {
        var beef = new HeldTemperature("Beef, rolled rib eye", 57, "your roast guide");
        Assert.Equal(75, FoodSafety.For(new("chicken", RiskyKind.Poultry), null)!.Celsius);
        // A guide somebody has changed to less than that is no guide to chicken.
        Assert.Equal(75, FoodSafety.For(new("chicken", RiskyKind.Poultry), new("Chicken: whole", 60, "your roast guide"))!.Celsius);
        Assert.Equal(beef, FoodSafety.For(new("beef", RiskyKind.Meat), beef));
        Assert.Null(FoodSafety.For(new("bacon", RiskyKind.Meat), beef));
        Assert.Null(FoodSafety.For(new("salmon", RiskyKind.Seafood), null));
        Assert.Null(FoodSafety.For(new("duck", RiskyKind.Poultry), null));

        Assert.Equal("Colour isn't a safe guide for chicken. Put a thermometer in the thickest part, away from any bone. It's ready at 75°C (Food Safety Information Council).", FoodSafety.Answer(new("chicken", RiskyKind.Poultry), FoodSafety.Bird, true).Why);
        Assert.DoesNotContain("°", FoodSafety.Line(new("salmon", RiskyKind.Seafood), null), StringComparison.Ordinal);
    }
}
