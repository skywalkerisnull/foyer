using Mise.Contracts.Plans.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Plans;
using Mise.Server.Recipes;

namespace Mise.UnitTests.Plans;

/// <summary>A meal of parts (ADR-0017): what it usually is, what's wrong with a choice, what a choice comes to on the plan, finding it and joining two.</summary>
public class MealsWithChoicesTests
{
    private static readonly Guid Dough = Guid.NewGuid(), Pesto = Guid.NewGuid(), Patty = Guid.NewGuid(), Mince = Guid.NewGuid(), Salsa = Guid.NewGuid();
    private static readonly IReadOnlyDictionary<Guid, ChosenRecipe> Recipes = new[]
    {
        new ChosenRecipe(Dough, "Slow dough", 4, Course.Main, 4), new(Pesto, "Basil pesto", 8, Course.Sauce, 0, 200, "g"), new(Patty, "Beef patties", 4, Course.Main, 0),
        new(Mince, "Taco mince", 4, Course.Main, 0), new(Salsa, "Tomato salsa", 6, Course.Unspecified, 0),
    }.ToDictionary(r => r.Id);
    private static readonly IReadOnlyDictionary<MealPartKind, string> Words = new Dictionary<MealPartKind, string>();

    private static Ingredient Line(string text, MealPartKind part, Guid? recipe = null, bool table = false)
    {
        var line = IngredientParser.Parse(text);
        line.Meal = new MealLine { Part = part, RecipeId = recipe?.ToString() ?? "", Make = recipe is not null, AtTable = table };
        return line;
    }

    private static SavedMealPart Part(MealPartKind kind, bool many, bool shared, params (string Text, Guid? Recipe, bool Usual)[] choices) => new()
    {
        Kind = kind, PickMany = many, Shared = shared,
        Choices = { choices.Select(c => new SavedMealChoice { Line = Line(c.Text, kind, c.Recipe), Usual = c.Usual }) },
    };

    private static SavedMeal Pizza() => new()
    {
        Name = "Pizza", Several = new MealSeveral { Count = 6, Sized = true, SizeMm = 229, WrittenMm = 229 }, HasChoices = true,
        Parts =
        {
            Part(MealPartKind.Base, false, true, ("Slow dough", Dough, true)),
            Part(MealPartKind.Sauce, false, false, ("60 g tomato sauce", null, true), ("30 g pesto", Pesto, false)),
            Part(MealPartKind.Topping, true, false, ("70 g mozzarella", null, true), ("40 g ham", null, false)),
            Part(MealPartKind.Garnish, true, false, ("basil", null, true)),
        },
    };

    private static string Text(IEnumerable<Ingredient> lines) => string.Join(", ", lines.Select(l => $"{l.Name}{(l.HasQuantity ? $" {l.Quantity:0.##}" : "")}"));

    [Fact]
    public void Its_usual_ones_are_ticked_to_begin_with()
    {
        var chosen = ChosenMeals.Usual(Pizza(), "usual", null, 4, 300);
        Assert.Equal("Slow dough", Text(chosen.Lines));
        Assert.Equal((229, ""), (chosen.Several.SizeMm, chosen.Several.Each));
        var kind = Assert.Single(chosen.Several.Pizzas);
        Assert.Equal(("House pizza", 6, 229, "tomato sauce 60, mozzarella 70, basil"), (kind.Name, kind.Count, kind.WrittenMm, Text(kind.Toppings)));
        Assert.Null(ChosenMeals.Problem(chosen, Pizza(), Words));
    }

    [Fact]
    [Setting("mise.meal_ticks")]
    public void A_home_may_start_from_last_time_or_from_nothing()
    {
        var last = new MealChosen { Lines = { Line("Slow dough", MealPartKind.Base, Dough) }, Several = new MealPizza { SizeMm = 300, Pizzas = { new Pizza { Name = "Ham", Count = 2, WrittenMm = 300 } } } };
        Assert.Equal(last, ChosenMeals.Usual(Pizza(), "last", last, 4, 300));
        Assert.Equal("House pizza", ChosenMeals.Usual(Pizza(), "last", null, 4, 300).Several.Pizzas[0].Name);
        var none = ChosenMeals.Usual(Pizza(), "none", last, 4, 300);
        Assert.Empty(none.Lines);
        Assert.Empty(none.Several.Pizzas);
    }

    [Fact]
    public void What_has_to_be_there_is_asked_for_in_the_homes_own_words()
    {
        var meal = Pizza();
        meal.Parts[1].Required = true;
        var chosen = ChosenMeals.Usual(meal, "usual", null, 4, 300);
        chosen.Several.Pizzas[0].Toppings.RemoveAt(0);
        Assert.Equal("Choose a sauce for House pizza.", ChosenMeals.Problem(chosen, meal, Words));
        Assert.Equal("Choose a gravy for House pizza.", ChosenMeals.Problem(chosen, meal, PartKinds.Words("Sauce = Gravy")));
        chosen.Several.Pizzas[0].Toppings.Add([Line("60 g tomato sauce", MealPartKind.Sauce), Line("20 g BBQ sauce", MealPartKind.Sauce)]);
        Assert.Equal("Choose only one sauce for House pizza.", ChosenMeals.Problem(chosen, meal, Words));
    }

    /// <summary>Pesto for two of six: made once as a dish, for as much of it as the two need; bought, it's a line on each.</summary>
    [Fact]
    public void A_sauce_that_is_made_is_a_dish_for_what_is_needed_of_it()
    {
        var chosen = ChosenMeals.Usual(Pizza(), "usual", null, 4, 300);
        var green = new Pizza { Name = "Green", Count = 2, WrittenMm = 229, Toppings = { Line("30 g pesto", MealPartKind.Sauce, Pesto) } };
        chosen.Several.Pizzas.Add(green);
        var plan = ChosenMeals.Plan(chosen, Recipes, new Dictionary<Guid, string>()).Plan!;
        Assert.Equal(Dough, plan.Main!.Recipe!.Id);
        var made = Assert.Single(plan.Dishes);
        // 60 g of a recipe of 8 serves that makes 200 g.
        Assert.Equal((Pesto, 3, Course.Sauce), (made.Recipe!.Id, made.Servings, made.Course));
        Assert.Empty(plan.Lines);

        green.Toppings[0].Meal.Make = false;
        Assert.Empty(ChosenMeals.Plan(chosen, Recipes, new Dictionary<Guid, string>()).Plan!.Dishes);
    }

    [Fact]
    public void A_pizza_needs_a_dough_that_says_what_it_makes()
    {
        var chosen = new MealChosen { Lines = { Line("Beef patties", MealPartKind.Base, Patty) }, Several = new MealPizza { Pizzas = { new Pizza { Name = "Ham", Count = 1 } } } };
        Assert.Equal(PizzaRules.NotADough, ChosenMeals.Plan(chosen, Recipes, new Dictionary<Guid, string>()).Problem);
    }

    /// <summary>Tacos: the mince is the meal, the salsa made is a dish of it, and the rest is bought for who's eating.</summary>
    [Fact]
    public void A_meal_is_what_is_cooked_for_it_and_nothing_when_nothing_is()
    {
        var tacos = new MealChosen { Lines = { Line("2 tortillas", MealPartKind.Bread), Line("Taco mince", MealPartKind.Main, Mince), Line("Tomato salsa", MealPartKind.Sauce, Salsa), Line("30 g cheese", MealPartKind.Topping, table: true) } };
        var plan = ChosenMeals.Plan(tacos, Recipes, new Dictionary<Guid, string>()).Plan!;
        Assert.Equal((Mince, "Tomato salsa", "tortillas 2, cheese 30"), (plan.Main!.Recipe!.Id, Assert.Single(plan.Dishes).Title, Text(plan.Lines)));

        var sandwiches = ChosenMeals.Plan(new MealChosen { Lines = { Line("2 slices bread", MealPartKind.Bread), Line("50 g ham", MealPartKind.Filling) } }, Recipes, new Dictionary<Guid, string>()).Plan!;
        Assert.Null(sandwiches.Main);
    }

    [Fact]
    public void Burgers_are_several_with_no_size()
    {
        var chosen = new MealChosen { Several = new MealPizza { Each = "burger", Pizzas = { new Pizza { Name = "Cheese", Count = 3, Toppings = { Line("Beef patties", MealPartKind.Main, Patty), Line("1 slice cheese", MealPartKind.Topping) } } } } };
        Assert.Null(ChosenMeals.Problem(chosen, null, Words));
        var plan = ChosenMeals.Plan(chosen, Recipes, new Dictionary<Guid, string>()).Plan!;
        Assert.Null(plan.Main);
        Assert.Equal((Patty, 3), (Assert.Single(plan.Dishes).Recipe!.Id, plan.Dishes[0].Servings));
        Assert.Equal(("burgers", "sandwiches", "potatoes", "pizzas"), (PizzaRules.Many("burger"), PizzaRules.Many("sandwich"), PizzaRules.Many("potato"), PizzaRules.Many(PizzaRules.One(""))));
    }

    [Fact]
    public void A_meal_is_found_by_its_name_first_then_its_other_names_then_what_is_in_it()
    {
        SavedMeal Named(string name, string other = "", string choice = "") => new() { Name = name, OtherNames = { other }, Parts = { Part(MealPartKind.Main, false, false, (choice.Length > 0 ? choice : "thing", null, true)) } };
        var found = MealSearch.Find([Named("Flatbread", choice: "pizza sauce"), Named("Friday night", other: "Pizza night"), Named("White pizza"), Named("Pizza"), Named("Roast")], "pizza");
        Assert.Equal(["Pizza", "White pizza", "Friday night", "Flatbread"], found.Select(m => m.Name));
        Assert.Equal((0, null), (MealSearch.Rank("Pizza", "  "), MealSearch.Rank("Roast", "pizza")));
    }

    [Fact]
    [Setting("mise.part_words")]
    public void A_home_has_its_own_words_for_the_parts()
    {
        var words = PartKinds.Words("Sauce = Gravy; toppings=Bits; Nonsense; Base =");
        Assert.Equal(("Gravy", "Bits", "Base", "To finish"), (PartKinds.Word(MealPartKind.Sauce, "", words), PartKinds.Word(MealPartKind.Topping, "", words), PartKinds.Word(MealPartKind.Base, "", words), PartKinds.Word(MealPartKind.Garnish, "To finish", words)));
    }

    [Fact]
    public void Two_meals_that_differ_by_one_part_are_offered_as_one_with_a_choice()
    {
        SavedMeal Roast(string id, string name, string sauce) => SavedMealReader.Finish(new SavedMeal
        {
            Id = id, Name = name, Dishes = { new SavedDish { Title = "Roast lamb", Course = Course.Main }, new SavedDish { Title = "Potatoes", Course = Course.Side }, new SavedDish { Title = "Carrots", Course = Course.Side }, new SavedDish { Title = sauce, Course = Course.Sauce } },
        }, Words);
        List<SavedMeal> meals = [Roast("a", "Roast with gravy", "Gravy"), Roast("b", "Roast with mint sauce", "Mint sauce"), SavedMealReader.Finish(new SavedMeal { Id = "c", Name = "Toast", Dishes = { new SavedDish { Title = "Toast" } } }, Words)];
        var alike = Assert.Single(JoinMeals.Alike(meals));
        Assert.Equal(["a", "b"], alike.Select(m => m.Id));
        Assert.Equal("sauce", JoinMeals.Difference(alike, Words));
        var joined = JoinMeals.Join(alike, "Roast");
        Assert.Equal(("a", "Roast", "Roast with gravy, Roast with mint sauce"), (joined.Id, joined.Name, string.Join(", ", joined.OtherNames)));
        var sauce = joined.Parts.Single(p => p.Kind == MealPartKind.Sauce);
        Assert.Equal([("Gravy", true), ("Mint sauce", false)], sauce.Choices.Select(c => (c.Line.Name, c.Usual)));
        Assert.Equal((false, true), (sauce.PickMany, joined.Parts.Single(p => p.Kind == MealPartKind.Side).Choices.All(c => c.Usual)));
        Assert.Empty(SavedMealRules.Validate(joined));
    }

    [Fact]
    public void A_meal_is_shown_as_its_main_dish_is_made()
    {
        var made = new Dictionary<string, Equipment> { ["beef"] = Equipment.Oven, ["gravy"] = Equipment.GravyBoat, ["mash"] = Equipment.Pot };
        static SavedDish Dish(string recipe, Course course) => new() { RecipeId = recipe, Title = recipe, Course = course };
        Equipment Shown(MealSeveral? several, params SavedDish[] dishes) => SavedMealRules.ShownEquipment(new SavedMeal { Several = several, Dishes = { dishes } }, made);

        Assert.Equal(Equipment.Oven, Shown(null, Dish("gravy", Course.Sauce), Dish("beef", Course.Main), Dish("mash", Course.Main)));
        Assert.Equal(Equipment.GravyBoat, Shown(null, Dish("", Course.Side), Dish("salad", Course.Side), Dish("gravy", Course.Sauce), Dish("mash", Course.Side)));
        // A main nobody knows it for isn't shown as its gravy.
        Assert.Equal(Equipment.Unspecified, Shown(null, Dish("gravy", Course.Sauce), Dish("stew", Course.Main)));
        Assert.Equal(Equipment.Unspecified, Shown(null, Dish("", Course.Main)));
        Assert.Equal(Equipment.PizzaOven, Shown(new MealSeveral { Sized = true }, Dish("mash", Course.Main)));
        Assert.Equal(Equipment.Pot, Shown(new MealSeveral { Each = "burger" }, Dish("mash", Course.Main)));
    }
}
