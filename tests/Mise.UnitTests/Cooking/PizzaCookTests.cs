using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Cooking;
using Mise.Server.Recipes;
using Mise.Server.Web;

namespace Mise.UnitTests.Cooking;

/// <summary>A pizza meal cooked: its dough's steps at the pizzas' scale, and one more for the toppings (ADR-0016).</summary>
public class PizzaCookTests
{
    private static readonly TimeZoneInfo Brisbane = TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane");
    private static readonly DateTimeOffset Serve = new(2026, 12, 19, 18, 30, 0, TimeSpan.FromHours(10));
    private const int Day = 1440;

    private static RecipeStep Step(string text, int minutes = 0, int celsius = 0) => new()
    {
        Text = text, Timing = new StepTiming { Kind = minutes > 0 ? StepTimingKind.Fixed : StepTimingKind.None, Minutes = minutes },
        Appliance = celsius > 0 ? Appliance.Oven : Appliance.Unspecified, Celsius = celsius,
    };

    private static RecipeStep Wait() => new() { Text = "Into the fridge.", Timing = new StepTiming { Kind = StepTimingKind.LongWait, WaitMinutes = 3 * Day, ShortestMinutes = 2 * Day, LongestMinutes = 3 * Day, PartName = "Make the dough", WaitPlace = WaitPlace.Fridge } };

    private static Recipe Dough(params RecipeStep[] steps) => new()
    {
        Id = "d", Title = "Slow dough", Servings = 4, Bases = 4, BaseMm = 300, Ingredients = { IngredientParser.Parse("600 g bread flour"), IngredientParser.Parse("1 tbsp olive oil") }, Method = { steps },
    };

    private static readonly PizzaKind[] Kinds =
        [new("Ham", 2, 300, [IngredientParser.Parse("60 g ham"), IngredientParser.Parse("80 g flour and cheese mix")]), new("Plain", 1, 300, []), new("Oily", 3, 200, [IngredientParser.Parse("1 tbsp olive oil")])];

    private static CookPlan Plan(Recipe dough, int size = 300, bool inches = false) => CookPlanner.Plan(PizzaCook.Of(
        new CookPlanInput(dough, null, 0, 0, Doneness.Unspecified, Serve, null, Serve.AddDays(-6)) { Inches = inches, Days = new OverDays { Zone = Brisbane, EarlyAt = new(18, 0), EatAt = new(18, 30) } }, size, Kinds));

    [Fact]
    public void Its_a_step_before_they_are_topped_with_every_topping()
    {
        var plan = Plan(Dough(Step("Mix the {bread flour}.", 10), Step("Roll each to {size}.", 10), Step("Top them.", 5), Step("Bake.", 10, 250)));
        Assert.Equal(["Mix the 900 g bread flour.", "Roll each to 30 cm.", "Get the toppings ready.", "Top them.", "Bake."], plan.Steps.Select(s => s.Text));
        Assert.Equal([1, 2, 3, 4, 5], plan.Steps.Select(s => s.Number));
        Assert.Equal(1.5, plan.Scale);
        Assert.Equal([PizzaStep.Unspecified, PizzaStep.Unspecified, PizzaStep.GetReady, PizzaStep.Top, PizzaStep.Unspecified], plan.Steps.Select(s => s.PizzaStep));
        // Dough first, then a line a topping a pizza, for all of that kind; a step before names none of them.
        Assert.Equal(["bread flour 900", "olive oil 1.5", "ham 120", "flour and cheese mix 160", "olive oil 6.75"], plan.Ingredients.Select(i => $"{i.Name} {i.Quantity}"));
        Assert.Equal([2, 3, 4], plan.Steps[2].IngredientIndexes);
        Assert.Equal([0], plan.Steps[0].IngredientIndexes);
        Assert.Equal(["Ham 2 2+2", "Plain 1 4+0", "Oily 3 4+1"], plan.Pizzas.Select(p => $"{p.Name} {p.Count} {p.FirstIngredient}+{p.IngredientCount}"));
        Assert.Equal(60, plan.Pizzas[0].Each[0].Quantity);
        Assert.Equal("6 pizzas, 30 cm (12\")", CookPlanText.Scale(plan));
        Assert.Equal((1.5, 1), (CookText.ScaleOf(plan, 1), CookText.ScaleOf(plan, 4)));
    }

    private static Ingredient For(string text, MealPartKind part, bool made = false, bool table = false)
    {
        var line = IngredientParser.Parse(text);
        line.Meal = new MealLine { Part = part, AtTable = table, Make = made, RecipeId = made ? Guid.NewGuid().ToString() : "" };
        return line;
    }

    /// <summary>What goes on last isn't got out with the rest or baked: it has a step of its own after the last bake. What's made for it is said, and isn't got out.</summary>
    [Fact]
    public void A_garnish_goes_on_once_its_out_of_the_oven()
    {
        PizzaKind[] kinds = [new("House", 2, 300, [For("basil", MealPartKind.Garnish), For("70 g mozzarella", MealPartKind.Topping)]), new("Green", 1, 300, [For("30 g pesto", MealPartKind.Sauce, made: true), For("2 tbsp parmesan", MealPartKind.Garnish)]), new("Plain", 1, 300, [])];
        var dough = Dough(Step("Mix.", 10), Step("Top them.", 5), Step("Bake.", 10, 250), Step("Slice."));
        dough.Photos.Add([.. Enumerable.Range(1, 4).Select(n => new RecipePhoto { Id = $"p{n}", StepNumber = n })]);
        var plan = CookPlanner.Plan(PizzaCook.Of(new CookPlanInput(dough, null, 0, 0, Doneness.Unspecified, Serve, null, Serve.AddDays(-1)), 300, kinds));
        Assert.Equal(["Mix.", "Get the toppings ready.", "Top them.", "Bake.", "Out of the oven, put on what goes on last.", "Slice."], plan.Steps.Select(s => s.Text));
        Assert.Equal([PizzaStep.Unspecified, PizzaStep.GetReady, PizzaStep.Top, PizzaStep.Unspecified, PizzaStep.Garnish, PizzaStep.Unspecified], plan.Steps.Select(s => s.PizzaStep));
        Assert.Equal(["p1", "", "p2", "p3", "", "p4"], plan.Steps.Select(s => string.Join(",", s.Photos.Select(p => p.Id))));
        string On(int step) => string.Join(", ", plan.Steps[step].IngredientIndexes.Select(i => plan.Ingredients[i].Name));
        Assert.Equal(("mozzarella", "basil, parmesan"), (On(1), On(4)));
        Assert.Equal(["mozzarella/basil", "pesto/parmesan", "/"], plan.Pizzas.Select(p => $"{string.Join(",", p.Each.Select(e => e.Name))}/{string.Join(",", p.Garnish.Select(e => e.Name))}"));
        Assert.DoesNotContain(plan.Ingredients, i => i.Name == "pesto");
    }

    /// <summary>An ordinary meal's own lines are for who's eating: got ready before its last step, or put out for everyone to help themselves.</summary>
    [Fact]
    public void A_meals_own_lines_are_got_ready_and_set_out()
    {
        var mince = new Recipe { Id = "m", Title = "Taco mince", Servings = 4, Ingredients = { IngredientParser.Parse("500 g mince") }, Method = { Step("Fry the mince.", 10), Step("Season it.", 5) } };
        var input = new CookPlanInput(mince, null, 6, 0, Doneness.Unspecified, Serve, null, Serve.AddDays(-1));
        Assert.Same(input, PizzaCook.Of(input, new MealToCook(null, [], [], "Tacos", "", true)));
        var plan = CookPlanner.Plan(PizzaCook.Of(input, new MealToCook(null, [], [For("2 tortillas", MealPartKind.Bread), For("30 g cheese", MealPartKind.Topping, table: true)], "Tacos", "", true)));
        Assert.Equal(["Fry the mince.", "Get the rest ready.", "Season it.", "Put everything on the table, and everyone makes their own."], plan.Steps.Select(s => s.Text));
        Assert.Equal(["mince 750", "tortillas 12", "cheese 180"], plan.Ingredients.Select(i => $"{i.Name} {i.Quantity}"));
        Assert.Equal([1], plan.Steps[1].IngredientIndexes);
        Assert.Equal([2], plan.Steps[3].IngredientIndexes);
        Assert.Equal((1, 2), (plan.MealLinesFirst, plan.MealLinesCount));
        Assert.Equal((1.5, 1), (CookText.ScaleOf(plan, 0), CookText.ScaleOf(plan, 2)));
    }

    /// <summary>Burgers have no size: buns from a recipe are made one each, and each kind is put together at the end.</summary>
    [Fact]
    public void Several_with_no_size_are_put_together_last()
    {
        var buns = new Recipe { Id = "b", Title = "Buns", Servings = 8, Ingredients = { IngredientParser.Parse("500 g flour") }, Method = { Step("Knead.", 10), Step("Bake.", 20, 200) } };
        var plan = CookPlanner.Plan(PizzaCook.Of(new CookPlanInput(buns, null, 0, 0, Doneness.Unspecified, Serve, null, Serve.AddDays(-1)),
            new MealToCook(0, [new("Cheese", 4, 0, [For("1 slice cheese", MealPartKind.Topping), For("parsley", MealPartKind.Garnish)])], [], "Burgers", "burger", true)));
        Assert.Equal(["Knead.", "Get the rest ready.", "Bake.", "Put each burger together."], plan.Steps.Select(s => s.Text));
        Assert.Equal((0.5, "burgers", "", 0), (plan.Scale, plan.PizzaWord, plan.PizzaSize, plan.PizzaMm));
        Assert.Equal(["cheese", "parsley"], plan.Pizzas[0].Each.Select(e => e.Name));
        Assert.Equal(4, plan.Ingredients[1].Quantity);
    }

    /// <summary>The added step isn't the recipe's: a photo of the bake stays with the bake, and none can be put on the toppings' step.</summary>
    [Fact]
    public void Each_steps_photos_are_the_recipes_own_for_it()
    {
        foreach (var wait in new[] { false, true })
        {
            var dough = wait ? Dough(Step("Mix.", 10), Wait(), Step("Top them.", 5), Step("Bake.", 10, 250)) : Dough(Step("Mix.", 10), Step("Roll."), Step("Top them.", 5), Step("Bake.", 10, 250));
            dough.Photos.Add([new RecipePhoto { Id = "main" }, .. Enumerable.Range(1, 4).Select(n => new RecipePhoto { Id = $"p{n}", StepNumber = n })]);
            Assert.Equal(["d 1 p1", "d 2 p2", " 0 ", "d 3 p3", "d 4 p4"], Plan(dough).Steps.Select(s => $"{s.RecipeId} {s.RecipeStepNumber} {string.Join(",", s.Photos.Select(p => p.Id))}"));
        }
    }

    [Fact]
    public void With_no_step_that_tops_them_its_before_the_last_bake()
    {
        Assert.Equal(["Bake it blind.", "Rest.", PizzaCook.ReadyText, "Put them in.", "Serve."],
            Plan(Dough(Step("Bake it blind.", 5, 200), Step("Rest."), Step("Put them in.", 8, 250), Step("Serve."))).Steps.Select(s => s.Text));
        Assert.Equal(["Shape.", PizzaCook.ReadyText, "Bake until golden."], Plan(Dough(Step("Shape."), Step("Bake until golden."))).Steps.Select(s => s.Text));
        // Said by the last thing to do, when nothing sounds like baking.
        Assert.Equal(["Shape.", PizzaCook.ReadyText, "Finish."], Plan(Dough(Step("Shape."), Step("Finish."))).Steps.Select(s => s.Text));
    }

    [Fact]
    public void A_three_day_dough_is_made_on_Wednesday_and_its_toppings_wait_for_Saturday()
    {
        var plan = Plan(Dough(Step("Mix.", 20), Wait(), Step("Shape.", 20), Step("Bake.", 10, 250)));
        Assert.Equal(["Make the dough", ""], plan.Parts.Select(p => p.Name));
        Assert.Equal(new DateOnly(2026, 12, 16), DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(plan.Parts[0].StartTime.ToDateTimeOffset(), Brisbane).DateTime));
        Assert.Equal(2, plan.Steps.Single(s => s.PizzaStep == PizzaStep.GetReady).Part);
        Assert.Equal(plan.Steps.Single(s => s.Text == "Bake.").Number - 1, plan.Steps.Single(s => s.PizzaStep == PizzaStep.GetReady).Number);
    }

    [Fact]
    public void A_dough_that_ends_with_its_wait_still_gets_its_toppings_ready() =>
        Assert.Equal(PizzaCook.ReadyText, Plan(Dough(Step("Mix.", 20), Wait())).Steps[^1].Text);

    [Fact]
    public void A_size_is_said_as_the_home_says_it_and_the_dough_alone_says_its_own()
    {
        var dough = Dough(Step("Roll each to {size}."), Step("Bake."));
        Assert.Equal("Roll each to 9\".", Plan(dough, 229, inches: true).Steps[0].Text);
        var alone = CookPlanner.Plan(new CookPlanInput(dough, null, 0, 0, Doneness.Unspecified, Serve, null, Serve));
        Assert.Equal(["Roll each to 30 cm.", "Bake."], alone.Steps.Select(s => s.Text));
        Assert.Empty(alone.Pizzas);
    }

    [Fact]
    public void How_many_are_made_is_the_nights_pizzas_and_for_the_dough_alone_its_bases_at_the_servings()
    {
        var dough = Dough(Step("Divide into {count} equal pieces."), Step("Bake."));
        Assert.Equal("Divide into 6 equal pieces.", Plan(dough).Steps[0].Text);
        Assert.Equal("Divide into 6 equal pieces.", Plan(dough, 200).Steps[0].Text); // however small, not by the dough's amounts
        var days = Dough(Step("Divide into {count} equal pieces.", 5), Wait(), Step("Shape all {count}."), Step("Bake."));
        Assert.Equal(["Divide into 6 equal pieces.", "Shape all 6."], Plan(days).Steps.Where(s => s.Text.Contains('6')).Select(s => s.Text));
        string[] Alone(Recipe recipe, int servings) => [.. CookPlanner.Plan(new CookPlanInput(recipe, null, servings, 0, Doneness.Unspecified, Serve, null, Serve.AddDays(-6)) { Days = new OverDays { Zone = Brisbane, EarlyAt = new(18, 0), EatAt = new(18, 30) } }).Steps.Select(s => s.Text)];
        Assert.Equal("Divide into 4 equal pieces.", Alone(dough, 0)[0]);
        Assert.Equal("Divide into 8 equal pieces.", Alone(dough, 8)[0]);
        Assert.Equal("Divide into 8 equal pieces.", Alone(days, 8)[0]);
        dough.Bases = 2;
        Assert.Equal("Divide into 2 equal pieces.", Alone(dough, 3)[0]); // one and a half is no number of pizzas
        Assert.Equal("Divide into 1 equal pieces.", Alone(dough, 1)[0]);
    }

    [Fact]
    public void Cooked_with_a_dish_its_toppings_stay_where_they_are()
    {
        var main = PizzaCook.Of(new CookPlanInput(Dough(Step("Shape.", 5), Step("Bake.", 10, 250)), null, 0, 0, Doneness.Unspecified, Serve, null, Serve.AddDays(-1)), 300, Kinds);
        var salad = new Recipe { Id = "s", Title = "Salad", Servings = 4, Ingredients = { IngredientParser.Parse("1 lettuce") }, Method = { Step("Tear the lettuce.", 7) } };
        var plan = CookPlanner.Together(main, [main with { Pizza = null, Recipe = salad, Servings = 4 }]);
        Assert.Equal(["ham", "lettuce"], new[] { plan.Pizzas[0].FirstIngredient, 5 }.Select(i => plan.Ingredients[i].Name));
        Assert.Equal(["Pizza", "Salad"], plan.Dishes.Select(d => d.Title));
        Assert.Equal(PizzaStep.GetReady, plan.Steps.Single(s => s.Text == PizzaCook.ReadyText).PizzaStep);
    }

    /// <summary>The oven is often heated in a step of its own, and the bake says nothing of it: the garnish still waits for the bake.</summary>
    [Theory]
    [InlineData("Bake for 10 minutes.", 0)]
    [InlineData("Into the oven until the crust is brown.", 10)]
    [InlineData("Grill until it bubbles.", 0)]
    public void A_bake_that_names_no_oven_is_still_the_bake(string bake, int minutes)
    {
        PizzaKind[] kinds = [new("House", 2, 300, [For("basil", MealPartKind.Garnish), For("70 g mozzarella", MealPartKind.Topping)])];
        string[] Steps(params RecipeStep[] steps) => [.. CookPlanner.Plan(PizzaCook.Of(new CookPlanInput(Dough(steps), null, 0, 0, Doneness.Unspecified, Serve, null, Serve.AddDays(-1)), 300, kinds)).Steps.Select(s => s.Text)];
        Assert.Equal(["Mix.", "Heat the oven with the stone in.", "Get the toppings ready.", "Top them.", bake, PizzaCook.GarnishText, "Slice."],
            Steps(Step("Mix.", 10), Step("Heat the oven with the stone in.", 0, 250), Step("Top them.", 5), Step(bake, minutes), Step("Slice.")));
        // And what's done once they're out isn't a bake.
        Assert.Equal(["Top them.", "Bake.", PizzaCook.GarnishText, "Out of the oven, rest them.", "Slice the cooked pizzas."],
            Steps(Step("Top them.", 5), Step("Bake.", 10, 250), Step("Out of the oven, rest them.", 5), Step("Slice the cooked pizzas."))[1..]);
    }
}
