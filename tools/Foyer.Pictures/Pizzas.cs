using Foyer.MadeUp;

namespace Foyer.Pictures;

/// <summary>The Pizza that comes with Mise, planned for the Saturday after next and being cooked, for its own pictures. Put in once the others are taken, so they don't show it.</summary>
internal static class Pizzas
{
    public static async Task PlanAsync(Household home, When when, Dictionary<string, string> ids)
    {
        await home.PostAsync("Alex", "mise/v1/starter-meals:add", new { starterIds = (string[])["pizza"] });
        var meal = (await home.GetAsync("Alex", "mise/v1/saved-meals"))["savedMeals"]!.AsArray().Single(m => (string?)m!["name"] == "Pizza")!;
        (ids["pizza"], ids["pizzaDay"]) = ((string)meal["id"]!, when.Day(9));

        // Three of the house pizza, and three that show what a sauce and a garnish of their own do.
        object Kind(string name, int count) => meal["kinds"]!.AsArray().Where(k => (string?)k!["name"] == name).Select(k => new { name, count, writtenMm = (int)k!["writtenMm"]!, toppings = k["toppings"]!.DeepClone() }).Single();
        var usual = meal["parts"]!.AsArray().Where(p => (bool?)p!["shared"] == true).SelectMany(p => p!["choices"]!.AsArray()).Where(c => (bool?)c!["usual"] == true).Select(c => c!["line"]!.DeepClone());
        var planned = await home.PostAsync("Alex", "mise/v1/meal-entries:planSaved", new
        {
            savedMealId = ids["pizza"], date = when.Day(8), slot = "MEAL_SLOT_LUNCH", chosen = new { lines = usual, several = new { sizeMm = 229, pizzas = new[] { Kind("House pizza", 3), Kind("Pesto and bocconcini", 2), Kind("Ham and zucchini", 1) } } },
        });
        var entry = planned["entries"]!.AsArray()[0]!;
        var session = await home.PostAsync("Alex", "mise/v1/cook-sessions", new { recipeId = (string)entry["recipeId"]!, mealEntryId = (string)entry["id"]!, startTime = when.Said(0, "17:40") });
        ids["pizzaCook"] = (string)session["id"]!;
        string Step(string kind) => session["plan"]!["steps"]!.AsArray().Single(s => (string?)s!["pizzaStep"] == "PIZZA_STEP_" + kind)!["number"]!.ToString();
        (ids["pizzaTop"], ids["pizzaGarnish"]) = (Step("TOP"), Step("GARNISH"));
    }
}
