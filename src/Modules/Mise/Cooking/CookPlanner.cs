using System.Globalization;
using Google.Protobuf.WellKnownTypes;
using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Recipes;

namespace Mise.Server.Cooking;

/// <summary>What one cook of a recipe is worked out from.</summary>
/// <param name="Servings">0 means the recipe's own.</param>
/// <param name="WeightGrams">Used only when <see cref="CookPlanner.NeedsWeight"/>.</param>
/// <param name="ServeTime">Work back from this. At most one of <paramref name="ServeTime"/> and <paramref name="StartTime"/>.</param>
/// <param name="StartTime">Work forward from this. With neither, the plan starts at <paramref name="Now"/>.</param>
/// <param name="Picks">What's picked from the recipe's pick groups; null: its defaults (<see cref="IngredientPicking"/>).</param>
public sealed record CookPlanInput(Recipe Recipe, RoastProfile? Profile, int Servings, int WeightGrams, Doneness Doneness,
    DateTimeOffset? ServeTime, DateTimeOffset? StartTime, DateTimeOffset Now, IngredientPicks? Picks = null)
{
    public HeatingUp Heats { get; init; } = HeatingUp.Usual;
    /// <summary>How a recipe with a long wait goes on its days; one without takes no notice of it.</summary>
    public OverDays Days { get; init; } = new();
    /// <summary>The line of <see cref="Recipe"/> that is what was weighed, once <see cref="WeighedMeat"/> has put the weight there.</summary>
    public Ingredient? Weighed { get; init; }
    /// <summary>Whether the home says pizza sizes in inches.</summary>
    public bool Inches { get; init; }
    /// <summary>For a pizza dough, how big each pizza is, as the home says it; null for any other recipe.</summary>
    public string? Size => (Pizza?.SizeMm ?? Recipe.BaseMm) is > 0 and var mm ? Plans.PizzaSize.Text(mm, Inches) : null;

    /// <summary>For a dough, how many bases are made: the night's pizzas, or by itself what it makes at <paramref name="scale"/>. 0 for any other recipe.</summary>
    public int Bases(double scale) => Pizza is { SizeMm: not null, Meal.Own: true } pizza ? pizza.Made : Plans.PizzaAmounts.Bases(Recipe.Bases, scale);
    /// <summary>For a pizza meal, its pizzas (<see cref="PizzaCook.Of"/> puts them here, and their step in <see cref="Recipe"/>); null for the recipe by itself.</summary>
    public PizzaCook? Pizza { get; init; }
}

/// <summary>What a meal cooked over days has had done, by the whole plan's own numbers.</summary>
/// <param name="StartPart">The part it was started at: those before it were over already.</param>
/// <param name="WaitsDone">When each long wait's step was ticked, by step number.</param>
/// <param name="StartedAt">When <paramref name="StartPart"/> was started; null when it's worked back from the serve time.</param>
public sealed record CookedSoFar(int StartPart, IReadOnlyDictionary<int, DateTimeOffset> WaitsDone, DateTimeOffset? StartedAt = null);

/// <summary>How many minutes this home's oven and air fryer take to heat up.</summary>
public sealed record HeatingUp(int Oven, int AirFryer)
{
    public static HeatingUp Usual { get; } = new(MiseSettings.OvenHeats.Usually(), MiseSettings.AirFryerHeats.Usually());

    public static HeatingUp Of(ISettings settings) => new(settings.Get(MiseSettings.OvenHeats), settings.Get(MiseSettings.AirFryerHeats));

    public int For(Appliance appliance) => appliance == Appliance.AirFryer ? AirFryer : Oven;
}

/// <summary>
/// Turns a recipe into a cook plan: ingredients scaled to the servings, and every method step timed from its rule
/// (fixed, per kg, or a stage of the roast guide via <see cref="RoastCalculator"/>) and placed on the clock.
/// Roast guide steps are pinned to the roast's clock times; the others are walked back from the serve time, each
/// ending where the next one starts and never later than a pinned step's start. Pure: phase 5's cook sessions reuse it.
/// </summary>
public static partial class CookPlanner
{
    /// <summary>A weight is asked for when the recipe links a roast guide or has a per-kg step.</summary>
    /// <remarks>Roast guide steps need one only through the guide: without a guide they are untimed.</remarks>
    public static bool NeedsWeight(Recipe recipe) =>
        recipe.RoastProfileId.Length > 0 || recipe.Method.Any(s => s.Timing?.Kind == StepTimingKind.PerKg);

    public static Dictionary<string, string> Validate(CookPlanInput input)
    {
        var errors = new Dictionary<string, string>();
        if (input.Servings is < 0 or > 100) errors["servings"] = "Servings must be between 1 and 100.";
        if (NeedsWeight(input.Recipe) && input.WeightGrams is < 100 or > 15000) errors["weight_grams"] = "Weigh it between 0.1 and 15 kg.";
        if (input.Profile is { } profile && DonenessError(profile, input.Doneness) is { } doneness) errors["doneness"] = doneness;
        // Over days, an early part starts at one time and the meal is eaten at another.
        if (input.ServeTime is not null && input.StartTime is not null && !LongWait.Splits(input.Recipe)) errors["serve_time"] = "Give a serve time or a start time, not both.";
        if (input.Picks is { } picks && picks.Names.Count > IngredientPicking.MaxPicks) errors["picks"] = "Pick at most 100 things.";
        return errors;
    }

    /// <summary>The field error for a doneness the guide has no timing for, or null when it is fine.</summary>
    public static string? DonenessError(RoastProfile profile, Doneness doneness) =>
        doneness != Doneness.Unspecified && profile.Timings.All(t => t.Doneness != doneness)
            ? $"This guide covers {string.Join(", ", profile.Timings.Select(t => RoastCalculator.DonenessName(t.Doneness).ToLowerInvariant()))}."
            : null;

    /// <summary>Works out the plan. Assumes <see cref="Validate"/> found nothing.</summary>
    public static CookPlan Plan(CookPlanInput input)
    {
        var recipe = input.Recipe;
        var servings = input.Servings > 0 ? input.Servings : recipe.Servings;
        var scale = input.Pizza is { SizeMm: { } size, Meal.Own: true } pizza ? Plans.PizzaAmounts.DoughScale(pizza.Made, size, recipe.Bases, recipe.BaseMm, recipe.Servings)
            : recipe.Servings > 0 && servings > 0 ? (double)servings / recipe.Servings : 1;
        var grams = NeedsWeight(recipe) ? input.WeightGrams : 0;
        input = WeighedMeat.In(input, scale, grams);

        if (LongWait.Splits(recipe))
        {
            var over = OverDays(input);
            var from = Math.Clamp(input.Days.From, 1, Split(recipe).Count);
            // Only the part being started now has a start to keep to.
            if (input.ServeTime is not null && (input.StartTime is null || from == Split(recipe).Count)) return over;
            if (over.Parts.FirstOrDefault(p => p.Number == from) is not { DoneTime: null }) return over;
            var began = input.StartTime ?? input.Now;
            if (HeatsFor(over, began) is not { Ticks: > 0 } heating) return over;
            over = OverDays(input with { StartTime = began + heating });
            over.StartTime = Timestamp.FromDateTimeOffset(began);
            over.Parts.First(p => p.Number == from).StartTime = over.StartTime;
            return over;
        }

        // The plan is the same shape whatever the clock says, so lay it out against the serve time; when working
        // forward, lay it out once against the start, measure the lead time, and lay it out again.
        CookPlan plan;
        if (input.ServeTime is { } serve) plan = Build(input, servings, scale, grams, serve);
        else
        {
            var start = input.StartTime ?? input.Now;
            var trial = Build(input, servings, scale, grams, start);
            var lead = trial.ServeTime.ToDateTimeOffset() - trial.StartTime.ToDateTimeOffset();
            plan = Build(input, servings, scale, grams, start + lead);
            HeatAlone(plan);
            if (HeatsFor(plan, start) is not { Ticks: > 0 } heating) return plan;
            plan = Build(input, servings, scale, grams, start + lead + heating);
            BeginAt(plan, start, heating);
        }

        HeatAlone(plan);
        return plan;

        void HeatAlone(CookPlan p) => Heat(p, p.Roast is { } roast && recipe.RoastProfileId.Length > 0 && input.Profile is { } profile ? [new Roasting(roast, profile, recipe.Title, true)] : [], recipe.Title, input.Heats);

        CookPlan OverDays(CookPlanInput i)
        {
            var over = OverDaysPlan(i, servings, scale, grams);
            Heat(over, over.Roast is { } meat && i.Profile is { } guide ? [new Roasting(meat, guide, recipe.Title, true)] : [], recipe.Title, i.Heats);
            return over;
        }
    }

    /// <summary>
    /// How long what's cooked in the oven or air fryer waits for it, when cooking starts at <paramref name="start"/>: nothing is turned on before then, so
    /// it's turned on then. Zero when there's time to heat it on the way. What was turned on for an earlier day's part isn't counted.
    /// </summary>
    private static TimeSpan HeatsFor(CookPlan plan, DateTimeOffset start) => plan.Heat
        .Where(h => h is { FromCelsius: 0, Celsius: > 0 } && h.Time.ToDateTimeOffset() < start && h.Time.ToDateTimeOffset().AddMinutes(h.HeatMinutes) >= start)
        .Select(h => start - h.Time.ToDateTimeOffset()).DefaultIfEmpty(TimeSpan.Zero).Max();

    /// <summary>A plan laid out <paramref name="heating"/> late begins at <paramref name="start"/> all the same: what comes before the first thing in the oven is done while it heats.</summary>
    private static void BeginAt(CookPlan plan, DateTimeOffset start, TimeSpan heating)
    {
        foreach (var step in plan.Steps.TakeWhile(s => (s.Appliance == Appliance.Unspecified || s.Minutes <= 0) && s.Timing?.Kind != StepTimingKind.RoastGuide))
            step.StartTime = Timestamp.FromDateTimeOffset(step.StartTime.ToDateTimeOffset() - heating);
        plan.StartTime = Timestamp.FromDateTimeOffset(start);
        plan.TotalMinutes = (int)Math.Round((plan.ServeTime.ToDateTimeOffset() - start).TotalMinutes, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// A meal of several recipes, all ready at the same time: each planned as it would be alone against the one serve time, their steps
    /// taken in clock order (each recipe's own order kept, the earlier dish first on a tie) and renumbered, their ingredients one
    /// recipe after another. Working forward, the longest recipe sets the serve time. The roast, weight, scale and servings are the main's;
    /// a dish that is a roast too (its own guide and weight) is timed by its guide, and its time in the oven is followed as heat changes.
    /// </summary>
    public static CookPlan Together(CookPlanInput main, IReadOnlyList<CookPlanInput> dishes)
    {
        if (dishes.Count == 0) return Plan(main);
        List<CookPlanInput> inputs = [main, .. dishes];
        var overDays = inputs.Any(i => LongWait.Splits(i.Recipe));
        var start = main.StartTime ?? main.Now;
        var forward = main.ServeTime is null ? inputs.Select(i => Plan(i with { ServeTime = null, StartTime = start })).ToList() : [];
        var serve = main.ServeTime ?? forward.Max(p => p.ServeTime.ToDateTimeOffset());
        // Over days, the part that was started keeps when it was.
        // The one that takes longest is as it is by itself, with what it waits for the oven.
        var plans = inputs.Select((i, d) => main.ServeTime is null && !LongWait.Splits(i.Recipe) && forward[d].ServeTime.ToDateTimeOffset() == serve ? forward[d]
            : Plan(i with { ServeTime = serve, StartTime = !LongWait.Splits(i.Recipe) ? null : main.ServeTime is null ? start : i.StartTime })).ToList();

        var meal = plans[0].Clone();
        meal.Steps.Clear();
        meal.Ingredients.Clear();
        meal.WeighedIngredients.Clear();
        var firstIngredient = new int[plans.Count];
        for (var d = 0; d < plans.Count; d++)
        {
            firstIngredient[d] = meal.Ingredients.Count;
            meal.Ingredients.AddRange(plans[d].Ingredients);
            meal.WeighedIngredients.AddRange(plans[d].WeighedIngredients.Select(i => i + firstIngredient[d]));
            meal.Dishes.Add(new CookPlanDish
            {
                RecipeId = plans[d].RecipeId, Title = inputs[d].Recipe.Title, Servings = plans[d].Servings, Scale = plans[d].Scale, IngredientCount = plans[d].Ingredients.Count,
            });
        }

        // Over days, what's done moves the times but must never renumber the steps, so their order is that of the waits as the recipes like them.
        var next = new int[plans.Count];
        foreach (var d in Order(overDays ? [.. inputs.Select(i => Nominal(i, serve))] : plans))
        {
            var step = plans[d].Steps[next[d]++].Clone();
            step.Number = meal.Steps.Count + 1;
            step.Dish = inputs[d].Recipe.Title;
            for (var i = 0; i < step.IngredientIndexes.Count; i++) step.IngredientIndexes[i] += firstIngredient[d];
            meal.Steps.Add(step);
        }

        if (overDays) JoinParts(meal, plans, inputs);
        var begins = plans.Min(p => p.StartTime.ToDateTimeOffset());
        meal.StartTime = Timestamp.FromDateTimeOffset(begins);
        meal.TotalMinutes = (int)Math.Round((serve - begins).TotalMinutes, MidpointRounding.AwayFromZero);
        // The main's roast has its own timeline (oven on, in, down); a dish's roast says so through heat changes.
        var roasts = new List<Roasting>();
        for (var d = 0; d < plans.Count; d++)
        {
            if (plans[d].Roast is { } roast && inputs[d].Recipe.RoastProfileId.Length > 0 && inputs[d].Profile is { } profile)
                roasts.Add(new Roasting(roast, profile, inputs[d].Recipe.Title, d == 0));
        }

        Heat(meal, roasts, main.Recipe.Title, main.Heats);
        return meal;
    }

    /// <summary>Whose step comes next, over and over: the earliest to start, the earlier recipe on a tie.</summary>
    private static List<int> Order(IReadOnlyList<CookPlan> plans)
    {
        var order = new List<int>();
        var next = new int[plans.Count];
        while (true)
        {
            var d = -1;
            for (var i = 0; i < plans.Count; i++)
            {
                if (next[i] < plans[i].Steps.Count && (d < 0 || plans[i].Steps[next[i]].StartTime.ToDateTimeOffset() < plans[d].Steps[next[d]].StartTime.ToDateTimeOffset())) d = i;
            }

            if (d < 0) return order;
            order.Add(d);
            next[d]++;
        }
    }

    /// <summary>An appliance at a heat (0: as it is) while something's in it.</summary>
    public sealed record ApplianceUse(Appliance Appliance, int Celsius, DateTimeOffset From, DateTimeOffset To, string Dish);

    /// <summary>When a plan has each appliance at what heat. <paramref name="profile"/>: its own roast's guide.</summary>
    public static IReadOnlyList<ApplianceUse> InUse(CookPlan plan, RoastProfile? profile, string title) =>
        [.. Uses(plan, plan.Roast is { } roast && profile is not null ? [new Roasting(roast, profile, title, true)] : [], title).Select(u => new ApplianceUse(u.Appliance, u.Celsius, u.From, u.To, u.Dish))];

    private sealed record Use(Appliance Appliance, int Celsius, DateTimeOffset From, DateTimeOffset To, string Dish, bool Announced);

    /// <summary>A roast in the plan: its guide's timeline, for <paramref name="Dish"/>. <paramref name="Announced"/>: the plan's own
    /// roast, whose timeline already says when the oven goes on and down.</summary>
    private sealed record Roasting(RoastPlan Roast, RoastProfile Profile, string Dish, bool Announced);

    private static List<Use> Uses(CookPlan plan, IReadOnlyList<Roasting> roasts, string title)
    {
        var uses = new List<Use>();
        foreach (var (roast, profile, dish, announced) in roasts)
        {
            foreach (var s in roast.Steps.Where(s => s.Kind is RoastStepKind.Initial or RoastStepKind.Roast && s.StartTime is not null))
            {
                var from = s.StartTime.ToDateTimeOffset();
                var celsius = s.Kind == RoastStepKind.Initial ? RoastCalculator.InitialCelsius(profile) : profile.OvenC;
                uses.Add(new Use(Appliance.Oven, celsius, from, from.AddMinutes(s.Minutes), dish, announced));
            }
        }

        foreach (var s in plan.Steps.Where(s => s.Appliance != Appliance.Unspecified && s.Minutes > 0))
        {
            var stepDish = s.Dish.Length > 0 ? s.Dish : title;
            if (s.Timing?.Kind == StepTimingKind.RoastGuide && roasts.Any(r => r.Dish == stepDish)) continue; // the roast's, above
            var from = s.StartTime.ToDateTimeOffset();
            uses.Add(new Use(s.Appliance, s.Celsius, from, from.AddMinutes(s.Minutes), stepDish, false));
        }

        return uses;
    }

    /// <summary>
    /// The plan's <see cref="CookPlan.Heat"/> and <see cref="CookPlan.Clashes"/>, from every step that names an appliance and the
    /// roast's time in the oven. Each appliance is followed through the steps in clock order: a step at a new temperature changes it
    /// (turning it on early enough to heat when it was off), unless another step still in there wants a different one, which is a
    /// clash and changes nothing; a step at 0 takes it as it is. It goes off when its last step ends. The roast's own steps already
    /// say when the oven goes on and down, so those changes are followed but not repeated, and a roast alone gets no "off".
    /// </summary>
    private static void Heat(CookPlan plan, IReadOnlyList<Roasting> roasts, string title, HeatingUp heats)
    {
        plan.Heat.Clear();
        plan.Clashes.Clear();
        var uses = Uses(plan, roasts, title);
        // Between one day's cooking and the next the oven is off; other plans are one stretch. Stable: the plan's order on a tie.
        foreach (var (appliance, mine) in uses.Select(u => u.Appliance).Distinct().Order()
            .SelectMany(a => Stretches([.. uses.Where(u => u.Appliance == a).OrderBy(u => u.From)], plan.Parts.Count > 0).Select(m => (a, m))))
        {
            var setting = 0;
            var setBy = "";
            var started = new List<Use>();
            foreach (var u in mine)
            {
                if (u.Celsius > 0 && u.Celsius != setting)
                {
                    var other = started.FirstOrDefault(o => o.To > u.From && o.Celsius > 0 && o.Celsius != u.Celsius);
                    if (other is not null)
                    {
                        plan.Clashes.Add(new HeatClash
                        {
                            Appliance = appliance, Dish = u.Dish, Celsius = u.Celsius, WithDish = other.Dish, WithCelsius = other.Celsius,
                            Time = Timestamp.FromDateTimeOffset(u.From),
                        });
                    }
                    else
                    {
                        if (!u.Announced)
                        {
                            var heating = setting == 0 ? heats.For(appliance) : 0;
                            plan.Heat.Add(new HeatChange
                            {
                                Appliance = appliance, Celsius = u.Celsius, FromCelsius = setting, Dish = u.Dish, HeatMinutes = heating,
                                Time = Timestamp.FromDateTimeOffset(u.From.AddMinutes(-heating)),
                            });
                        }

                        setting = u.Celsius;
                        setBy = u.Dish;
                    }
                }

                started.Add(u);
            }

            if (setting > 0 && mine.Any(u => !u.Announced)) // a roast by itself: its own steps say it all
            {
                plan.Heat.Add(new HeatChange
                {
                    Appliance = appliance, Celsius = 0, FromCelsius = setting, Dish = setBy, Time = Timestamp.FromDateTimeOffset(mine.Max(u => u.To)),
                });
            }
        }

        var ordered = plan.Heat.OrderBy(h => h.Time.ToDateTimeOffset()).ToList(); // stable: the oven before the air fryer on a tie
        plan.Heat.Clear();
        plan.Heat.AddRange(ordered);
    }

    private static readonly TimeSpan LeftOnAtMost = TimeSpan.FromHours(4);

    private static IEnumerable<List<Use>> Stretches(List<Use> uses, bool overDays)
    {
        var stretch = new List<Use>();
        foreach (var use in uses)
        {
            if (overDays && stretch.Count > 0 && use.From - stretch.Max(u => u.To) > LeftOnAtMost)
            {
                yield return stretch;
                stretch = [];
            }

            stretch.Add(use);
        }

        if (stretch.Count > 0) yield return stretch;
    }

    private static CookPlan Build(CookPlanInput input, int servings, double scale, int grams, DateTimeOffset serve)
    {
        var recipe = input.Recipe;
        var profile = recipe.RoastProfileId.Length > 0 ? input.Profile : null;
        var roast = profile is null ? null : RoastCalculator.Plan(profile, grams, input.Doneness, serve, input.Heats);

        var steps = recipe.Method.Select((s, i) => Time(i + 1, s, StepText.Show(s.Text, recipe.Ingredients, scale, input.Picks, input.Size, input.Bases(scale)), input, profile, roast, grams)).ToList();

        // Walk back from the serve time, last step first.
        var cursor = serve;
        var starts = new DateTimeOffset[steps.Count];
        for (var i = steps.Count - 1; i >= 0; i--)
        {
            if (steps[i].Pinned is { } pinned)
            {
                starts[i] = pinned;
                if (pinned < cursor) cursor = pinned;
            }
            else
            {
                cursor = cursor.AddMinutes(-steps[i].Step.Minutes);
                starts[i] = cursor;
            }
        }

        var timed = steps.Select((s, i) => (s, i)).Where(x => x.s.Pinned is not null || x.s.Step.Minutes > 0).Select(x => x.i).ToList();
        var planStart = serve;
        foreach (var i in timed) if (starts[i] < planStart) planStart = starts[i];
        if (roast is not null)
        {
            foreach (var r in roast.Steps)
            {
                var at = r.StartTime.ToDateTimeOffset();
                if (at < planStart) planStart = at;
            }
        }

        var prepAndCook = Math.Max(0, recipe.PrepMinutes) + Math.Max(0, recipe.CookMinutes);
        if (prepAndCook > (serve - planStart).TotalMinutes) planStart = serve.AddMinutes(-prepAndCook);

        // Untimed steps before the first timed one start with the plan.
        var firstTimed = timed.Count > 0 ? timed[0] : steps.Count;
        for (var i = 0; i < firstTimed; i++) starts[i] = planStart;

        return Made(input, servings, scale, grams, roast, planStart, serve, steps, starts);
    }

    private static CookPlan Made(CookPlanInput input, int servings, double scale, int grams, RoastPlan? roast, DateTimeOffset planStart, DateTimeOffset serve,
        IReadOnlyList<Timed> steps, IReadOnlyList<DateTimeOffset> starts)
    {
        var recipe = input.Recipe;
        var plan = new CookPlan
        {
            RecipeId = recipe.Id,
            Servings = servings,
            Scale = scale,
            Roast = roast,
            StartTime = Timestamp.FromDateTimeOffset(planStart),
            ServeTime = Timestamp.FromDateTimeOffset(serve),
            TotalMinutes = (int)Math.Round((serve - planStart).TotalMinutes, MidpointRounding.AwayFromZero),
            WeightGrams = grams,
            Doneness = roast?.Doneness ?? Doneness.Unspecified,
        };
        // Only the lines in use: those outside a pick group, and the picked ones.
        var lines = IngredientPicking.Used(recipe.Ingredients, input.Picks);
        plan.Ingredients.AddRange(lines.Select(i => AmountText.Scaled(i, scale)));
        if (input.Weighed is not null && lines.FindIndex(l => ReferenceEquals(l, input.Weighed)) is >= 0 and var weighed) plan.WeighedIngredients.Add(weighed);
        // By the words written: an amount's "2 cloves" isn't the spice.
        var ingredientsByStep = StepIngredients.Assign(lines, recipe.Method.Select((s, i) => input.Pizza?.Added.Contains(i) == true ? "" : StepText.Plain(s.Text)).ToList());
        for (var i = 0; i < steps.Count; i++)
        {
            steps[i].Step.StartTime = Timestamp.FromDateTimeOffset(starts[i]);
            steps[i].Step.IngredientIndexes.AddRange(ingredientsByStep[i]);
            plan.Steps.Add(steps[i].Step);
        }

        input.Pizza?.AddTo(plan, input.Inches, servings);
        return plan;
    }

    private sealed record Timed(CookStep Step, DateTimeOffset? Pinned);

    private static Timed Time(int number, RecipeStep source, string text, CookPlanInput input, RoastProfile? profile, RoastPlan? roast, int grams)
    {
        // The recipe's own number for it, which its photos go by: none for a step its meal puts in.
        var own = input.Pizza?.Own(number) ?? number;
        var timing = source.Timing ?? new StepTiming { Kind = StepTimingKind.None };
        var step = new CookStep
        {
            Number = number, Text = text, Timing = timing, Appliance = source.Appliance, Celsius = source.Celsius, RecipeId = own > 0 ? input.Recipe.Id : "", RecipeStepNumber = own,
            Photos = { input.Recipe.Photos.Where(p => own > 0 && p.StepNumber == own) },
        };
        switch (timing.Kind)
        {
            case StepTimingKind.Fixed:
                step.Minutes = timing.Minutes;
                break;
            case StepTimingKind.PerKg:
                step.Minutes = (int)Math.Round(timing.MinutesPerKg * grams / 1000.0 + timing.PlusMinutes, MidpointRounding.AwayFromZero);
                step.TimingNote = PerKgNote(timing.MinutesPerKg, grams, timing.PlusMinutes);
                break;
            case StepTimingKind.RoastGuide when profile is not null && roast is not null:
                var stage = timing.RoastStage == RoastStage.Unspecified ? RoastStage.Oven : timing.RoastStage;
                var byKind = roast.Steps.ToDictionary(s => s.Kind);
                RoastStep? pin;
                switch (stage)
                {
                    case RoastStage.Bench:
                        step.Minutes = profile.BenchMinutes;
                        // No bench time: the stage is empty, at the moment it would end (the oven going in).
                        pin = byKind.GetValueOrDefault(RoastStepKind.Bench) ?? byKind.GetValueOrDefault(RoastStepKind.Initial) ?? byKind[RoastStepKind.Roast];
                        break;
                    case RoastStage.Rest:
                        step.Minutes = profile.RestMinutes;
                        pin = byKind[RoastStepKind.Rest];
                        break;
                    default:
                        step.Minutes = roast.OvenMinutes;
                        pin = byKind.GetValueOrDefault(RoastStepKind.Initial) ?? byKind[RoastStepKind.Roast];
                        var perKg = profile.Timings.First(t => t.Doneness == roast.Doneness).MinutesPerKg;
                        step.TimingNote = PerKgNote(perKg, grams, profile.InitialMinutes);
                        break;
                }

                return new Timed(step, pin.StartTime.ToDateTimeOffset());
        }

        // A roast guide step whose recipe no longer links a guide is untimed (minutes stay 0).
        return new Timed(step, null);
    }

    private static string PerKgNote(double minutesPerKg, int grams, int plus)
    {
        var note = $"{minutesPerKg.ToString("0.##", CultureInfo.InvariantCulture)} min per kg × {(grams / 1000.0).ToString("0.###", CultureInfo.InvariantCulture)} kg";
        return plus > 0 ? $"{note} + {plus} min" : note;
    }
}
