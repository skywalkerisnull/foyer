using System.Globalization;
using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Household.V1;
using Mise.Contracts.Plans.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Cooking;
using Mise.Server.Plans;
using Mise.Server.Recipes;

namespace Mise.Server.Web;

/// <summary>Cook session copy (pure): the Cook tab's "Cooking now" card and cook mode (m-cook, m-cook-step, m-cook-all,
/// m-cook-timer-done, d-cook). People are looked up by id; <c>meId</c> is the signed-in person ("you").</summary>
public static class CookText
{
    /// <summary>On a meal's own button while it's being cooked, wherever it's shown; "Carry on" between its parts.</summary>
    public static string UnderWay(CookSession session) => session.Resting ? "Carry on" : "Cooking now";

    /// <summary>The cook's own page.</summary>
    public static string At(CookSession session) => $"/mise/cook/sessions/{Uri.EscapeDataString(session.Id)}";

    /// <summary>"Join Dad", "Join Dad and Ella", "Join Dad, Ella and Sam"; "Join in" with nobody to name.</summary>
    public static string JoinLabel(IReadOnlyList<string> names) => names.Count == 0 ? "Join in" : $"Join {Names(names)}";

    /// <summary>"Dad", "Dad and Ella", "Dad, Ella and Sam".</summary>
    public static string Names(IReadOnlyList<string> names) => names.Count switch
    {
        0 => "",
        1 => names[0],
        _ => $"{string.Join(", ", names.Take(names.Count - 1))} and {names[^1]}",
    };

    /// <summary>
    /// The Cook tab's line for tonight's meal with a serve time, from the first row of its worked-back timeline:
    /// "Start by 2:01 pm · Out of the fridge" (a plain "Start" row names its first step instead), or "Should have started
    /// at 2:01 pm" once that's over a minute ago.
    /// </summary>
    public static string StartBy(TimelineRow first, DateTimeOffset now)
    {
        if (first.Start < now.AddMinutes(-1)) return $"Should have started at {first.Time}";
        var what = first.Title == "Start" ? first.Sub : first.Title;
        return what.Length > 0 ? $"Start by {first.Time} · {what}" : $"Start by {first.Time}";
    }

    /// <summary>
    /// The weight and doneness the Cook tab plans a meal's recipe with: none for a recipe that needs no weight, the one kept on the
    /// meal for a roast (its doneness, else as roasts are <paramref name="liked"/>); null for a roast with no weight kept, which can't be worked back.
    /// </summary>
    public static (int Grams, Doneness Doneness)? RoastInput(Recipe recipe, RoastProfile? profile, MealEntry meal, Doneness liked = Doneness.Unspecified)
    {
        if (!CookPlanner.NeedsWeight(recipe)) return (0, profile is null ? Doneness.Unspecified : RoastCalculator.DonenessOr(profile, liked));
        return MealRoasts.Stored(meal.WeightGrams, (short)meal.Doneness, profile, liked);
    }

    /// <summary>"Serve 6:00 pm · set the weight to see when to start": a roast can't be worked back until it's weighed.</summary>
    public static string WeighToStart(string serveClock) => $"Serve {serveClock} · set the weight to see when to start";

    /// <summary>"Live · 2 cooking".</summary>
    public static string Live(int cooks) => $"Live · {cooks} cooking";

    /// <summary>"Started by Dad · serves 5 + 4 to freeze", or "Started by Dad · serves 5" with nothing to freeze.</summary>
    public static string Started(string startedBy, int servings, int extra, int later = 0) => $"Started by {startedBy} · serves {Serves(servings, extra, later)}";

    /// <summary>"Thursday", as leftovers are never a week on.</summary>
    public static string Day(string date) => Plans.Weeks.TryParse(date, out var day) ? MealText.DayName(day) : date;

    /// <summary>"4 portions of Beef curry for Thursday"; "2 portions of Beef curry" when they're for no meal yet.</summary>
    public static string ToFreeze(FreezeNow what) => $"{Plural(what.Portions, "portion")} of {what.Title}{(what.Date.Length > 0 ? $" for {Day(what.Date)}" : "")}";

    /// <summary>"5", "5 + 4 to freeze", "5 + 4 for later": <paramref name="later"/> is for the meal's leftovers on other days.</summary>
    public static string Serves(int servings, int extra, int later) => $"{servings}{(extra > 0 ? $" + {extra} to freeze" : "")}{(later > 0 ? $" + {later} for later" : "")}";

    /// <summary>The step the session is on: the first not done, else the last (0 for a recipe with no steps).</summary>
    public static int CurrentStep(CookSession session)
    {
        var steps = session.Plan?.Steps;
        if (steps is null || steps.Count == 0) return 0;
        return steps.OrderBy(s => s.Number).FirstOrDefault(s => s.DoneByPersonId.Length == 0)?.Number ?? steps.Max(s => s.Number);
    }

    /// <summary>"Step 4 of 9"; "No steps" for a recipe without a method.</summary>
    public static string StepOf(CookSession session)
    {
        var count = session.Plan?.Steps.Count ?? 0;
        return count == 0 ? "No steps" : $"Step {CurrentStep(session)} of {count}";
    }

    /// <summary>The session's cooks as people, in the order they joined (anyone no longer in the household is left out).</summary>
    public static IReadOnlyList<Person> Cooks(CookSession session, IReadOnlyList<Person> people) =>
        session.Cooks.Select(c => people.FirstOrDefault(p => p.Id == c.PersonId)).OfType<Person>().ToList();

    /// <summary>The name of whoever started it, or "Someone".</summary>
    public static string StarterName(CookSession session, IReadOnlyList<Person> people) =>
        people.FirstOrDefault(p => p.Id == session.StartedByPersonId)?.Name ?? "Someone";

    /// <summary>"Dad is on this", "You're on this", or "" when nobody has claimed the step (or it is done).</summary>
    public static string Claim(CookStep step, IReadOnlyList<Person> people, string? meId) =>
        step.DoneByPersonId.Length > 0 || step.ClaimedByPersonId.Length == 0 ? ""
        : step.ClaimedByPersonId == meId ? "You're on this"
        : $"{NameOf(step.ClaimedByPersonId, people)} is on this";

    /// <summary>"Done by Mum", "Done by you", or "" while the step isn't done.</summary>
    public static string DoneBy(CookStep step, IReadOnlyList<Person> people, string? meId) =>
        step.DoneByPersonId.Length == 0 ? ""
        : step.DoneByPersonId == meId ? "Done by you"
        : $"Done by {NameOf(step.DoneByPersonId, people)}";

    /// <summary>"Step 4 of 9".</summary>
    public static string StepCount(int n, int total) => $"Step {n} of {total}";

    /// <summary>The dish an ingredient is for, when a meal's dishes are cooked together; null for a recipe by itself.</summary>
    public static CookPlanDish? DishOf(CookPlan plan, int ingredient)
    {
        foreach (var dish in plan.Dishes)
        {
            if (ingredient < dish.IngredientCount) return dish;
            ingredient -= dish.IngredientCount;
        }

        return null;
    }

    /// <summary>The pizza an ingredient is a topping of; null for the dough's own, and for any other recipe.</summary>
    public static CookPlanPizza? PizzaOf(CookPlan plan, int ingredient) =>
        plan.Pizzas.FirstOrDefault(p => ingredient >= p.FirstIngredient && ingredient < p.FirstIngredient + p.IngredientCount);

    /// <summary>Whether an ingredient is one of the meal's own lines for everyone, not of any recipe.</summary>
    public static bool IsMealLine(CookPlan plan, int ingredient) => ingredient >= plan.MealLinesFirst && ingredient < plan.MealLinesFirst + plan.MealLinesCount;

    /// <summary>A step Mise adds for what goes on them, or what's set out: its ingredients are listed under each one's name.</summary>
    public static bool ByPizza(CookStep step) => step.PizzaStep is PizzaStep.GetReady or PizzaStep.Garnish or PizzaStep.SetOut;

    /// <summary>"Ham × 2", or its name alone when there's one.</summary>
    public static string PizzaTitle(CookPlanPizza pizza) => pizza.Count > 1 ? $"{pizza.Name} × {pizza.Count}" : pizza.Name;

    /// <summary>
    /// The plan's ingredients in the groups they're got out in: each dish's, and in a pizza meal the dough's and each pizza's. A title is null for a recipe by itself.
    /// </summary>
    public static IReadOnlyList<(string? Title, IReadOnlyList<int> Lines)> Groups(CookPlan plan) => Groups(plan, Enumerable.Range(0, plan.Ingredients.Count));

    /// <summary>The same for some of them, as a step's own.</summary>
    public static IReadOnlyList<(string? Title, IReadOnlyList<int> Lines)> Groups(CookPlan plan, IEnumerable<int> lines) =>
        [.. lines.GroupBy(i => PizzaOf(plan, i) is { } pizza ? PizzaTitle(pizza) : !IsMealLine(plan, i) && DishOf(plan, i) is { } dish && !(plan.Pizzas.Count > 0 && dish == plan.Dishes[0]) ? dish.Title : IsMealLine(plan, i) ? "For everyone" : plan.Pizzas.Count > 0 ? "The dough" : null)
            .Select(g => (g.Key, (IReadOnlyList<int>)[.. g]))];

    /// <summary>What an ingredient's quantity was multiplied by: its dish's, else the recipe's.</summary>
    public static double ScaleOf(CookPlan plan, int ingredient) => plan.WeighedIngredients.Contains(ingredient) || PizzaOf(plan, ingredient) is not null || IsMealLine(plan, ingredient) ? 1 : DishOf(plan, ingredient)?.Scale ?? plan.Scale;

    /// <summary>The progress bar read out: "Steps 1 to 3 done, step 4 in progress, step 8 claimed by Ella"; "All 9 steps
    /// done".</summary>
    public static string ProgressLabel(CookSession session, IReadOnlyList<Person> people, int current, string? meId)
    {
        var steps = session.Plan?.Steps.OrderBy(s => s.Number).ToList() ?? [];
        if (steps.Count == 0) return "No steps";
        var done = steps.Where(s => s.DoneByPersonId.Length > 0).Select(s => s.Number).ToList();
        if (done.Count == steps.Count) return $"All {steps.Count} steps done";

        var parts = new List<string>();
        if (done.Count > 0) parts.Add($"{(done.Count == 1 ? "Step" : "Steps")} {Ranges(done)} done");
        if (steps.Any(s => s.Number == current && s.DoneByPersonId.Length == 0)) parts.Add($"step {current} in progress");
        foreach (var s in steps.Where(s => s.Number != current && s.DoneByPersonId.Length == 0 && s.ClaimedByPersonId.Length > 0))
        {
            parts.Add($"step {s.Number} claimed by {(s.ClaimedByPersonId == meId ? "you" : NameOf(s.ClaimedByPersonId, people))}");
        }

        var label = string.Join(", ", parts);
        return label.Length == 0 ? StepCount(current, steps.Count) : char.ToUpperInvariant(label[0]) + label[1..];
    }

    /// <summary>"Live · 3 cooking", and its label "Live · 3 cooking: Mum, Dad, Ella cooking".</summary>
    public static (string Text, string Aria) LiveLabel(IReadOnlyList<Person> cooks) =>
        (Live(cooks.Count), $"{Live(cooks.Count)}: {string.Join(", ", cooks.Select(c => c.Name))} cooking");

    /// <summary>"Started by Dad · serves 5 + 4 to freeze".</summary>
    public static string StartedBy(CookSession session, IReadOnlyList<Person> people) =>
        session.Plan is { Pizzas.Count: > 0 } pizza ? $"Started by {StarterName(session, people)} · {PizzaText.Made(pizza)}" : Started(StarterName(session, people), session.Servings, session.ExtraToFreeze, session.LaterServings);

    /// <summary>"×2.25 · 9 portions (5 + 4 to freeze)"; "9 portions" at the recipe's own size.</summary>
    public static string Portions(CookSession session)
    {
        if (session.Plan is { Pizzas.Count: > 0 } pizza) return PizzaText.Made(pizza);
        var total = session.Servings + session.ExtraToFreeze + session.LaterServings;
        var scale = session.Plan is { Scale: > 0 } p && Math.Abs(p.Scale - 1) > 0.0001 ? $"×{Number(p.Scale)} · " : "";
        var split = total > session.Servings ? $" ({Serves(session.Servings, session.ExtraToFreeze, session.LaterServings)})" : "";
        return $"{scale}{total} {(total == 1 ? "portion" : "portions")}{split}";
    }

    /// <summary>"Spaghetti bolognese · 3 of 9 done".</summary>
    public static string DoneCount(CookSession session)
    {
        var steps = session.Plan?.Steps ?? [];
        return $"{session.Title} · {steps.Count(s => s.DoneByPersonId.Length > 0)} of {steps.Count} done";
    }

    /// <summary>A step's first clause, for labels: up to the first comma, " and " or full stop, at most 32 characters
    /// ("Add the mince and cook…" → "Add the mince"; "Simmer, lid ajar…" → "Simmer").</summary>
    public static string Clause(string text)
    {
        var t = (text ?? "").Trim();
        var cut = t.Length;
        foreach (var mark in new[] { ",", " and ", "." })
        {
            var i = t.IndexOf(mark, StringComparison.Ordinal);
            // The dot in "1.1 kg" ends nothing.
            while (mark == "." && i >= 0 && i + 1 < t.Length && char.IsAsciiDigit(t[i + 1])) i = t.IndexOf(mark, i + 1, StringComparison.Ordinal);
            if (i > 0 && i < cut) cut = i;
        }

        t = t[..cut].Trim();
        if (t.Length <= 32) return t;
        var head = t[..31];
        var space = head.LastIndexOf(' ');
        return (space > 0 ? head[..space] : head).TrimEnd() + "…";
    }

    /// <summary>A step's clause with a lower-case first letter, for the middle of a line ("stir in tomato paste").</summary>
    public static string LowerClause(string text)
    {
        var c = Clause(text);
        return c.Length == 0 ? c : char.ToLowerInvariant(c[0]) + c[1..];
    }

    /// <summary>"Step 4 · Add the mince" for a step's timer; a free timer's label, plus " · Ella" when someone else set it.</summary>
    public static string TimerLabel(CookTimer timer, CookPlan plan, IReadOnlyList<Person> people, string? meId)
    {
        if (timer.StepNumber > 0) return $"Step {timer.StepNumber} · {Clause(StepText(plan, timer.StepNumber))}";
        return timer.StartedByPersonId.Length == 0 || timer.StartedByPersonId == meId || people.All(p => p.Id != timer.StartedByPersonId)
            ? timer.Label
            : $"{timer.Label} · {NameOf(timer.StartedByPersonId, people)}";
    }

    /// <summary>A timer's short name: its step's clause, or a free timer's label ("Heat the oil", "Pasta water").</summary>
    public static string TimerName(CookTimer timer, CookPlan plan) =>
        timer.StepNumber > 0 ? Clause(StepText(plan, timer.StepNumber)) : timer.Label;

    /// <summary>The timer done heading: "Simmer done".</summary>
    public static string AlarmTitle(CookTimer timer, CookPlan plan) => $"{TimerName(timer, plan)} done";

    /// <summary>"Step 6 · set by Dad", "Step 6 · set by you"; "Set by Ella" for a free timer.</summary>
    public static string SetBy(CookTimer timer, IReadOnlyList<Person> people, string? meId)
    {
        var who = timer.StartedByPersonId == meId ? "you" : NameOf(timer.StartedByPersonId, people);
        return timer.StepNumber > 0 ? $"Step {timer.StepNumber} · set by {who}" : $"Set by {who}";
    }

    /// <summary>"2:41"; "1:05:00" from an hour; "0:00" when it's up.</summary>
    public static string Countdown(int seconds)
    {
        var s = Math.Max(0, seconds);
        return s >= 3600 ? $"{s / 3600}:{s / 60 % 60:00}:{s % 60:00}" : $"{s / 60}:{s % 60:00}";
    }

    /// <summary>A countdown read out: "2 minutes 41 seconds", "45 minutes", "1 hour 1 minute".</summary>
    public static string Spoken(int seconds)
    {
        var s = Math.Max(0, seconds);
        var parts = new List<string>();
        if (s >= 3600) parts.Add(Plural(s / 3600, "hour"));
        if (s / 60 % 60 > 0) parts.Add(Plural(s / 60 % 60, "minute"));
        if (s % 60 > 0 || parts.Count == 0) parts.Add(Plural(s % 60, "second"));
        return string.Join(" ", parts);
    }

    /// <summary>"5 of 11 ticked" (ticks past the plan's ingredients are ignored).</summary>
    public static string TickedCount(CookSession session)
    {
        var count = session.Plan?.Ingredients.Count ?? 0;
        return $"{session.TickedIngredients.Count(i => i >= 0 && i < count)} of {count} ticked";
    }

    /// <summary>A scaled quantity as a cook reads it: "1.13 kg" (from 1125 g), "4½ tbsp", "2"; "" with no quantity.</summary>
    public static string Amount(Ingredient ingredient) => AmountText.First(ingredient);

    /// <summary>"1.13 kg beef mince", "3 g · 1 tsp dry yeast", "parmesan, to serve".</summary>
    public static string IngredientLine(Ingredient ingredient)
    {
        var amount = AmountText.Both(ingredient);
        return amount.Length > 0 ? $"{amount} {IngredientName(ingredient)}" : IngredientName(ingredient);
    }

    /// <summary>"parmesan, to serve": the line without its amounts.</summary>
    public static string IngredientName(Ingredient ingredient) => ingredient.Note.Length > 0 ? $"{ingredient.Name}, {ingredient.Note}" : ingredient.Name;

    /// <summary>"×2.25 of 500 g", "×2 of 1½ g · ½ tsp": what the scaled line was in the recipe. "" at the recipe's own size or with no quantity.</summary>
    public static string ScaledFrom(Ingredient ingredient, double scale) =>
        !ingredient.HasQuantity || scale <= 0 || Math.Abs(scale - 1) < 0.0001 ? ""
        : $"×{Number(scale)} of {AmountText.Both(AmountText.Scaled(ingredient, 1 / scale))}";

    /// <summary>The next button: "Next: stir in tomato paste", or "Done" on the last step.</summary>
    public static string NextLabel(CookPlan plan, int n)
    {
        var next = plan.Steps.FirstOrDefault(s => s.Number == n + 1);
        return next is null ? "Done" : $"Next: {LowerClause(next.Text)}";
    }

    /// <summary>A cook's line in the Cooks column: "Step 4 · add the mince", or "Free · claim a step".</summary>
    public static string Doing(CookSession session, Person person)
    {
        var step = session.Plan?.Steps.OrderBy(s => s.Number)
            .FirstOrDefault(s => s.ClaimedByPersonId == person.Id && s.DoneByPersonId.Length == 0);
        return step is null ? "Free · claim a step" : $"Step {step.Number} · {LowerClause(step.Text)}";
    }

    /// <summary>The finish screen's heading well before the time to eat.</summary>
    public const string FinishNow = "Finish now?";

    /// <summary>"Eat", or "Ready" for what's cooked ahead of the day it's eaten (ADR-0019): the word before its serve time.</summary>
    public static string EatWord(CookSession session) => session.CookedAhead ? "Ready" : "Eat";

    /// <summary>"It's for 6:30 pm.", or "It's for Saturday 2, 6:30 pm." when it's cooked over days.</summary>
    public static string EatingAt(CookPlan plan, TimeZoneInfo zone, bool ahead = false) => $"It's {(ahead ? "ready" : "for")} {WaitText.When(plan.ServeTime.ToDateTimeOffset(), zone, plan)}.";

    /// <summary>The finish screen's heading (m-cook-finished): "Dinner's ready" after the meal entry's slot, "Ready to eat"
    /// with no meal (Call 10).</summary>
    public static string ReadyHeading(MealSlot? slot, bool ahead = false) => ahead ? "It's cooked" : slot switch
    {
        MealSlot.Breakfast => "Breakfast's ready",
        MealSlot.Lunch => "Lunch's ready",
        MealSlot.Snacks => "Snacks are ready",
        MealSlot.Dinner => "Dinner's ready",
        MealSlot.Supper => "Supper's ready",
        _ => "Ready to eat",
    };

    /// <summary>"All 9 steps done by Mum, Dad and Ella. 5 to eat, 4 portions to freeze."; "7 of 9 steps done by Mum and Dad.
    /// 5 to eat." Whoever did a step is named in the order they joined.</summary>
    public static string FinishedLine(CookSession session, IReadOnlyList<Person> people)
    {
        var steps = session.Plan?.Steps ?? [];
        var done = steps.Where(s => s.DoneByPersonId.Length > 0).ToList();
        var joined = session.Cooks.Select(c => c.PersonId).ToList();
        var doers = done.Select(s => s.DoneByPersonId).Distinct()
            .OrderBy(id => joined.IndexOf(id) is >= 0 and var i ? i : int.MaxValue)
            .Select(id => NameOf(id, people)).ToList();
        var count = done.Count == steps.Count && steps.Count > 0 ? $"All {Plural(steps.Count, "step")} done" : $"{done.Count} of {steps.Count} steps done";
        var by = doers.Count > 0 ? $" by {Names(doers)}" : "";
        var freeze = session.ExtraToFreeze > 0 ? $", {Plural(session.ExtraToFreeze, "portion")} to freeze" : "";
        var later = session.LaterServings > 0 ? $", {session.LaterServings} for later" : "";
        if (session.Plan is { Pizzas.Count: > 0 } pizza) return $"{count}{by}. {PizzaText.Made(pizza)}.";
        return $"{count}{by}. {session.Servings} to eat{freeze}{later}.";
    }

    /// <summary>What the Cook tab says once a cook is finished: "Spaghetti bolognese is finished. It's marked as cooked on the plan."</summary>
    public static string FinishedNotice(CookSession session, bool parent)
    {
        var plan = session.MarkedCooked ? " It's marked as cooked on the plan."
            : session.MealEntryId.Length > 0 && !parent ? " Ask an adult to mark it cooked." : "";
        return $"{session.Title} is finished.{plan}{(session.FrozenBatchId.Length == 0 ? "" : session is { ExtraToFreeze: 0, LaterServings: > 0 } ? " What's for later is in the freezer." : " The extra is in the freezer.")}";
    }

    private static string StepText(CookPlan plan, int n) => plan.Steps.FirstOrDefault(s => s.Number == n)?.Text ?? "";

    private static string NameOf(string personId, IReadOnlyList<Person> people) =>
        people.FirstOrDefault(p => p.Id == personId)?.Name ?? "Someone";

    private static string Plural(int n, string unit) => n == 1 ? $"1 {unit}" : $"{n} {unit}s";

    private static string Number(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    // "1 to 3", "1 to 3 and 5", "1, 2 and 4".
    private static string Ranges(IReadOnlyList<int> numbers)
    {
        var ranges = new List<string>();
        for (var i = 0; i < numbers.Count;)
        {
            var j = i;
            while (j + 1 < numbers.Count && numbers[j + 1] == numbers[j] + 1) j++;
            if (j - i >= 2)
            {
                ranges.Add($"{numbers[i]} to {numbers[j]}");
                i = j + 1;
            }
            else
            {
                ranges.Add($"{numbers[i]}");
                i++;
            }
        }

        return Names(ranges);
    }
}
