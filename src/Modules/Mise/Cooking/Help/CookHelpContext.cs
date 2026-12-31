using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Web;

namespace Mise.Server.Cooking.Help;

/// <summary>Something asked before in this cook, and the answer.</summary>
public sealed record AskedBefore(string Question, bool Photo, string Answer);

/// <summary>
/// What goes with a question (ADR-0012): the recipe being cooked and where it's up to, and nothing else of the household's. It's put together here from named things, so something new on a recipe or a cook isn't sent until somebody
/// writes it in here. No people, no days or times of day, no rest of the plan, no other dish's recipe, no kitchen timers and no address a recipe came from.
/// </summary>
/// <param name="Text">The question and all that goes with it, as JSON: to a model it's data, apart from what it's told to do.</param>
/// <param name="Risky">The meat, poultry, seafood, eggs or reheated food there is anywhere in it.</param>
/// <param name="InHand">The dish, the step they're on, what's used in it and what was asked just before.</param>
/// <param name="Temperatures">Those it holds, in °C. An answer may give no other.</param>
/// <param name="Guide">What the dish's own roast guide says, when it has one.</param>
public sealed record CookHelpContext(string Text, RiskyFood? Risky, IReadOnlyList<string> InHand, IReadOnlyCollection<double> Temperatures, HeldTemperature? Guide)
{
    /// <summary>The rest of this cook's chat that goes along: enough to know what "it" is.</summary>
    public const int MostBefore = 6;

    private static readonly JsonSerializerOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <param name="recipeOf">The recipe of the dish being asked about.</param>
    /// <param name="allergies">What those eating can't have. Whose it is isn't asked for.</param>
    public static CookHelpContext Of(CookSession session, int stepNumber, Recipe recipe, RoastProfile? profile, IEnumerable<string> allergies, string question, bool photo, IReadOnlyList<AskedBefore> before, DateTimeOffset now)
    {
        var plan = session.Plan;
        var step = plan.Steps.FirstOrDefault(s => s.Number == stepNumber);
        var (dish, first, count) = DishOf(plan, step);
        var steps = plan.Steps.Where(s => dish is null || s.Dish == dish.Title).OrderBy(s => s.Number).ToList();
        var food = Enumerable.Range(first, count).Select(i => (Index: i, Line: OneLine(CookText.IngredientLine(plan.Ingredients[i])))).ToList();
        var ticked = session.TickedIngredients.ToHashSet();

        var its = new JsonObject { ["title"] = OneLine(recipe.Title) };
        if (OneLine(recipe.Description) is { Length: > 0 } notes) its["notes"] = notes;
        its["servings"] = dish?.Servings ?? session.Servings + session.ExtraToFreeze + session.LaterServings;
        its["ingredients"] = Array(food.Select(f => (JsonNode)new JsonObject { ["what"] = f.Line, ["ticked"] = ticked.Contains(f.Index) }));
        its["steps"] = Array(steps.Select(s => StepOf(s, s.Number == stepNumber, now)));

        var timers = session.Timers.Where(t => steps.Any(s => s.Number == t.StepNumber)).Select(t => TimerOf(t, now)).ToList();
        HeldTemperature? guide = null;
        // A roast's guide is the first recipe's.
        if (plan.Roast is { } roast && (dish is null || dish.RecipeId == plan.RecipeId))
        {
            its["roast"] = new JsonObject
            {
                ["weight"] = Weight(roast.WeightGrams), ["cooked_to"] = RoastCalculator.DonenessName(roast.Doneness).ToLowerInvariant(), ["guide_says_celsius"] = roast.TargetCoreC,
            };
            if (roast.TargetCoreC > 0) guide = new(profile?.Name ?? "", roast.TargetCoreC, "your roast guide");
        }
        else if (dish is null && plan.WeightGrams > 0) its["weight"] = Weight(plan.WeightGrams);

        var said = new JsonObject { ["question"] = OneLine(question), ["photo"] = photo ? "attached" : "none" };
        if (before.Count > 0) said["asked_before"] = Array(before.TakeLast(MostBefore).Select(b => (JsonNode)new JsonObject { ["question"] = OneLine(b.Question), ["had_photo"] = b.Photo, ["answer"] = OneLine(b.Answer) }));
        said["recipe"] = its;
        if (timers.Count > 0) said["timers"] = Array(timers);
        var cant = allergies.Select(OneLine).Where(a => a.Length > 0).Select(OneOf).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        if (cant.Count > 0) said["allergies"] = Array(cant.Select(a => (JsonNode)$"someone eating has {An(a)} {a.ToLowerInvariant()} allergy"));

        string[] words = [recipe.Title, recipe.Description, .. food.Select(f => f.Line), .. steps.Select(s => s.Text)];
        List<string> inHand = step is null ? [recipe.Title] : [recipe.Title, step.Text, .. step.IngredientIndexes.Where(i => i >= 0 && i < plan.Ingredients.Count).Select(i => plan.Ingredients[i].Name)];
        if (before.Count > 0) inHand.Add(before[^1].Question);
        var risky = FoodSafety.Find([.. words, question, .. before.Select(b => b.Question)]);
        var held = risky is null ? null : FoodSafety.For(risky, guide);
        if (held is not null) said["temperature_with_a_source"] = new JsonObject { ["for"] = risky!.Name, ["celsius"] = held.Celsius, ["source"] = held.Source };
        double[] temperatures = [.. words.Append(question).SelectMany(FoodSafety.TemperaturesIn), .. steps.Where(s => s.Celsius > 0).Select(s => (double)s.Celsius), .. new[] { held?.Celsius, guide?.Celsius }.OfType<int>().Select(c => (double)c)];
        return new(said.ToJsonString(Plain), risky, inHand, temperatures.ToHashSet(), guide);
    }

    /// <summary>The dish a step is for, and where its ingredients are among the plan's. Null for a recipe by itself.</summary>
    internal static (CookPlanDish? Dish, int First, int Count) DishOf(CookPlan plan, CookStep? step)
    {
        if (plan.Dishes.Count == 0) return (null, 0, plan.Ingredients.Count);
        var first = 0;
        foreach (var dish in plan.Dishes)
        {
            if (step is null || dish.Title == step.Dish) return (dish, first, Math.Min(dish.IngredientCount, plan.Ingredients.Count - first));
            first += dish.IngredientCount;
        }

        return (plan.Dishes[0], 0, plan.Dishes[0].IngredientCount);
    }

    private static JsonObject StepOf(CookStep s, bool here, DateTimeOffset now)
    {
        var step = new JsonObject { ["number"] = s.Number, ["text"] = OneLine(s.Text) };
        if (here) step["they_are_here"] = true;
        if (s.Minutes > 0) step["minutes"] = s.Minutes;
        if (s.Celsius > 0) (step["in"], step["celsius"]) = (s.Appliance == Appliance.AirFryer ? "air fryer" : "oven", s.Celsius);
        if (s.DoneTime is { } done) step["done"] = $"{Length(now - done.ToDateTimeOffset())} ago";
        return step;
    }

    private static JsonNode TimerOf(CookTimer t, DateTimeOffset now)
    {
        var (whole, end) = (TimeSpan.FromSeconds(t.DurationSeconds), t.EndTime?.ToDateTimeOffset());
        var timer = new JsonObject { ["step"] = t.StepNumber, ["set_for"] = Length(whole) };
        if (t.State is CookTimerState.Running or CookTimerState.Done && end is { } at) timer[at <= now ? "rang" : "has_run"] = at <= now ? Length(now - at) + " ago" : Length(whole - (at - now));
        else if (t.State == CookTimerState.Paused) timer["has_run"] = Length(whole - TimeSpan.FromSeconds(t.RemainingSeconds)) + ", paused";
        else timer["has_run"] = "over";
        return timer;
    }

    /// <summary>"22 minutes", "3 hours", "2 days": how long, and never when.</summary>
    internal static string Length(TimeSpan of)
    {
        var minutes = Math.Max(0, (int)Math.Round(of.TotalMinutes));
        return minutes < 120 ? Many(minutes, "minute") : minutes < 48 * 60 ? Many((int)Math.Round(minutes / 60.0), "hour") : Many((int)Math.Round(minutes / 1440.0), "day");
        static string Many(int n, string what) => string.Create(CultureInfo.InvariantCulture, $"{n} {what}{(n == 1 ? "" : "s")}");
    }

    private static string Weight(int grams) => string.Create(CultureInfo.InvariantCulture, $"{grams / 1000.0:0.##} kg");

    /// <summary>"Tree nuts" is "tree nut", to say what the allergy is.</summary>
    private static string OneOf(string food) => food.LastIndexOf(' ') is var at && at < 0 ? Plans.ShoppingListBuilder.Singular(food.ToLowerInvariant()) : food[..(at + 1)] + Plans.ShoppingListBuilder.Singular(food[(at + 1)..].ToLowerInvariant());

    private static string An(string food) => "aeiou".Contains(char.ToLowerInvariant(food[0])) ? "an" : "a";

    private static JsonArray Array(IEnumerable<JsonNode> of) => new([.. of]);

    /// <summary>Without line ends, so a name at the start of one is still a name in JSON.</summary>
    private static string OneLine(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
