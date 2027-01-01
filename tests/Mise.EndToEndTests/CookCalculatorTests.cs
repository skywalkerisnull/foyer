using System.Text.Json;
using System.Text.Json.Nodes;
using Google.Protobuf;
using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Cooking;
using Mise.Server.Recipes;
using Mise.Server.Web;

namespace Mise.EndToEndTests;

/// <summary>The phone's calculators (<c>js/cook-calc.js</c>) against the server's: the same questions, the same answers.</summary>
[Collection(E2eCollection.Name)]
public class CookCalculatorTests(E2eFixture fixture)
{
    private static readonly JsonFormatter Json = new(JsonFormatter.Settings.Default.WithFormatDefaultValues(true));
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane");
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 6, 41, 13, TimeSpan.Zero);

    private static RoastProfile Profile(string name, int bench, int initial, string note, int rest) => new()
    {
        Id = name, Name = name, OvenC = 180, BenchMinutes = bench, InitialMinutes = initial, InitialNote = note, RestMinutes = rest,
        Timings =
        {
            new RoastTiming { Doneness = Doneness.Rare, MinutesPerKg = 17.5, TargetCoreC = 52 },
            new RoastTiming { Doneness = Doneness.MediumRare, MinutesPerKg = 22.25, TargetCoreC = 57 },
            new RoastTiming { Doneness = Doneness.WellDone, MinutesPerKg = 35, TargetCoreC = 74 },
        },
    };

    private static RecipeStep Step(string text, StepTimingKind kind = StepTimingKind.None, int minutes = 0, double perKg = 0, int plus = 0, RoastStage stage = RoastStage.Unspecified) =>
        new() { Text = text, Timing = new StepTiming { Kind = kind, Minutes = minutes, MinutesPerKg = perKg, PlusMinutes = plus, RoastStage = stage } };

    private static RecipeStep Heat(RecipeStep step, Appliance appliance, int celsius)
    {
        step.Appliance = appliance;
        step.Celsius = celsius;
        return step;
    }

    private static Ingredient Line(double? quantity, string unit, string name, string note = "")
    {
        var line = new Ingredient { Unit = unit, Name = name, Note = note };
        if (quantity is { } q) line.Quantity = q;
        return line;
    }

    /// <summary>A line measured two ways.</summary>
    private static Ingredient Line(double quantity, string unit, double second, string secondUnit, string name, string note = "")
    {
        var line = Line(quantity, unit, name, note);
        (line.SecondQuantity, line.SecondUnit) = (second, secondUnit);
        return line;
    }

    private static Recipe Recipe(string profile, int prep, int cook, params RecipeStep[] method)
    {
        var recipe = new Recipe { Id = "r", Title = "Roast Beef", Servings = 4, PrepMinutes = prep, CookMinutes = cook, RoastProfileId = profile };
        recipe.Method.AddRange(method);
        recipe.Ingredients.AddRange(
        [
            Line(500, "g", "beef mince"), Line(1.5, "tbsp", "olive oil"), Line(1, "", "onion", "diced"), Line(null, "", "salt and pepper"), Line(1.0 / 3, "cup", "cherry tomatoes"),
            Line(2.125, "kg", "potatoes"), Line(0.1, "tsp", "chilli"), Line(12.5, "ml", "radishes"), Line(400, "ml", "stock"), Line(7, "", "bay leaves"), Line(0.6, "l", "peaches"),
            Line(1.5, "g", 0.5, "tsp", "dry yeast"), Line(500, "g", 4, "cup", "bread flour"), Line(1, "cup", 250, "ml", "milk", "warm"), Line(2, "clove", "garlic"), Line(0.02, "g", 0.0002, "cup", "saffron"),
        ]);
        // A pick group: pumpkin and parsnip by default, carrots offered.
        foreach (var (name, picked) in new[] { ("pumpkin", true), ("Carrots", false), ("parsnip", true) })
        {
            var line = Line(300, "g", name);
            line.PickGroup = "Vegetables";
            line.PickedByDefault = picked;
            recipe.Ingredients.Insert(3, line);
        }

        // One or the other: thighs unless the breast is picked.
        foreach (var (name, picked) in new[] { ("chicken thighs", true), ("chicken breast", false) })
        {
            var line = Line(750, "g", name);
            line.PickGroup = "Chicken";
            line.PickOne = true;
            line.PickedByDefault = picked;
            recipe.Ingredients.Add(line);
        }

        return recipe;
    }

    /// <summary>As Mise has always had it, and a home that says otherwise (<see cref="MiseSettings.OvenHeats"/>): the sums on the phone are its own too.</summary>
    public static TheoryData<int, int> Homes => new() { { HeatingUp.Usual.Oven, HeatingUp.Usual.AirFryer }, { 35, 0 }, { 5, 10 } };

    /// <summary>What a phone is told of <paramref name="heats"/>, as <c>/offline/data</c> has it.</summary>
    private static string Ways(HeatingUp heats) => (CookWays.Usual with { Heats = heats }).ToJson().ToJsonString();

    private static IEnumerable<CookPlanInput> Cases(HeatingUp heats)
    {
        var recipes = new (Recipe Recipe, RoastProfile? Profile)[]
        {
            (Recipe("", 15, 30, Step("Brown the minces in oil.", StepTimingKind.Fixed, 8), Step("Add the onions; stir."), Step("Simmer with stock and tomato", StepTimingKind.Fixed, 45)), null),
            (Recipe("", 0, 0, Step("Boil the potato."), Step("Season with pepper.")), null),
            (Recipe("", 5, 0), null),
            // Amounts in the steps: found by name, by note, one thing or another, not picked, no amount, gone and unclear; and braces left over.
            (Recipe("", 0, 0, Step("Whisk {bread flour}, {yeast} and {milk, warm}.", StepTimingKind.Fixed, 5), Step("Brown {Chicken} with {garlic} and {pumpkin}, {carrots}."),
                Step("Add {salt and pepper}, {walnuts}, { saffron } and {} to the } potatoes {."), Step("Tip in {beef mince}; stir. Rest.", StepTimingKind.Fixed, 3)), null),
            (Recipe("", 10, 0, Step("Heat the oven."), Step("Roast it.", StepTimingKind.PerKg, 0, 41.5, 12), Step("Rest.", StepTimingKind.Fixed, 10)), null),
            (Recipe("beef", 20, 0, Step("Take it out.", StepTimingKind.RoastGuide, stage: RoastStage.Bench), Step("Peel the potatoes.", StepTimingKind.Fixed, 15),
                Step("In it goes.", StepTimingKind.RoastGuide, stage: RoastStage.Oven), Step("Rest it.", StepTimingKind.RoastGuide, stage: RoastStage.Rest), Step("Gravy.", StepTimingKind.Fixed, 5)),
                Profile("beef", 60, 20, "220°C to brown", 20)),
            (Recipe("pork", 0, 300, Step("Straight in.", StepTimingKind.RoastGuide), Step("Crackle.")), Profile("pork", 0, 30, "hot for the crackling", 15)),
            (Recipe("lamb", 0, 0, Step("Bench.", StepTimingKind.RoastGuide, stage: RoastStage.Bench), Step("Carve.", StepTimingKind.PerKg, 0, 3, 0)), Profile("lamb", 0, 0, "", 0)),
            (Recipe("", 0, 0, Heat(Step("Bake.", StepTimingKind.Fixed, 40), Appliance.Oven, 180), Heat(Step("Grill.", StepTimingKind.Fixed, 5), Appliance.Oven, 240),
                Heat(Step("Air fry.", StepTimingKind.Fixed, 12), Appliance.AirFryer, 200)), null),
            // Something to do while the oven heats, and something in the air fryer before it.
            (Recipe("", 0, 0, Step("Get it out."), Step("Chop.", StepTimingKind.Fixed, 4), Heat(Step("Air fry.", StepTimingKind.Fixed, 2), Appliance.AirFryer, 200),
                Heat(Step("Bake.", StepTimingKind.Fixed, 40), Appliance.Oven, 180)), null),
            (Recipe("", 0, 0, Step("A guide that's gone.", StepTimingKind.RoastGuide, stage: RoastStage.Oven), Step("Serve.", StepTimingKind.Fixed, 1)), null),
        };
        foreach (var (recipe, profile) in recipes)
        foreach (var servings in new[] { 0, 1, 3, 5, 7, 18 })
        foreach (var grams in CookPlanner.NeedsWeight(recipe) ? [100, 1250, 2600, 3333] : new[] { 0 })
        foreach (var doneness in profile is null ? [Doneness.Unspecified] : new[] { Doneness.Unspecified, Doneness.Rare, Doneness.WellDone })
        foreach (var serve in new DateTimeOffset?[] { null, Now.AddHours(1), new DateTimeOffset(2026, 12, 21, 8, 30, 0, TimeSpan.Zero) })
        foreach (var picks in servings is 1 or 7 ? new[] { null, Picks(" CARROTS ", "pumpkin", "gone", "Chicken Breast", "chicken thighs"), Picks() } : [null])
        {
            yield return new CookPlanInput(recipe, profile, servings, grams, doneness, serve, serve is null ? Now : null, Now, picks) { Heats = heats };
        }
    }

    private static IngredientPicks Picks(params string[] names)
    {
        var picks = new IngredientPicks();
        picks.Names.AddRange(names);
        return picks;
    }

    [Theory, MemberData(nameof(Homes))]
    public async Task The_phone_works_out_what_the_server_does(int ovenHeats, int airFryerHeats)
    {
        var heats = new HeatingUp(ovenHeats, airFryerHeats);
        var page = await fixture.SignInAsync("aubrey");
        await page.GotoAsync(fixture.BaseUrl + "/mise/_assets/offline-cook.html");
        var cases = Cases(heats).ToList();
        Assert.True(cases.Count > 300);
        var asked = new JsonArray([.. cases.Select(c => new JsonObject
        {
            ["recipe"] = JsonNode.Parse(Json.Format(c.Recipe)), ["profile"] = c.Profile is null ? null : JsonNode.Parse(Json.Format(c.Profile)), ["servings"] = c.Servings,
            ["grams"] = c.WeightGrams, ["doneness"] = JsonNode.Parse(Json.Format(new PlanRoastRequest { Doneness = c.Doneness }))!["doneness"]!.DeepClone(),
            ["serve"] = c.ServeTime?.ToUnixTimeMilliseconds(), ["start"] = c.StartTime?.ToUnixTimeMilliseconds(),
            ["picks"] = c.Picks is null ? null : JsonNode.Parse(Json.Format(c.Picks)),
        })]);
        var answered = JsonDocument.Parse(await page.EvaluateAsync<string>(
            """
            ([asked, now, ways]) => {
              const c = window.miseCalc;
              c.use(JSON.parse(ways));
              return JSON.stringify(JSON.parse(asked).map((input) => {
                const p = c.plan(input);
                return { plan: p, rows: c.rows(p, input.profile).map((r) => `${r.time}|${r.title}|${r.sub}|${r.minutes}`), scale: c.scaleText(p), summary: c.summary(p, now),
                  late: c.lateWarning(p, now), amounts: p.ingredients.map((i) => c.amount(i)), seconds: p.ingredients.map((i) => c.second(i)), clauses: p.steps.map((s) => c.clause(s.text)), from: p.ingredients.map((i) => c.scaledFrom(i, p.scale)) };
              }));
            }
            """, new object[] { asked.ToJsonString(), Now.ToUnixTimeMilliseconds(), Ways(heats) })).RootElement;

        for (var i = 0; i < cases.Count; i++)
        {
            var c = cases[i];
            var mine = CookPlanner.Plan(c);
            var theirs = answered[i];
            var at = $"case {i}: {c.Recipe.RoastProfileId} {c.Servings} {c.WeightGrams} {c.Doneness} {c.ServeTime}";
            var phone = JsonParser.Default.Parse<CookPlan>(theirs.GetProperty("plan").GetRawText());
            Assert.True(mine.Equals(phone), $"{at}\n{Apart(mine, phone)}");
            Assert.Equal(CookPlanText.Rows(mine, c.Profile, Zone).Select(r => $"{r.Time}|{r.Title}|{r.Sub}|{r.Minutes}"), Texts(theirs, "rows"));
            Assert.Equal(CookPlanText.Scale(mine), theirs.GetProperty("scale").GetString());
            Assert.Equal(CookPlanText.Summary(mine, Zone, new DateOnly(2026, 12, 20)), theirs.GetProperty("summary").GetString());
            Assert.Equal(CookPlanText.LateWarning(mine, Now, Zone), theirs.GetProperty("late").GetString());
            Assert.Equal(mine.Ingredients.Select(CookText.Amount), Texts(theirs, "amounts"));
            Assert.Equal(mine.Ingredients.Select(AmountText.Second), Texts(theirs, "seconds"));
            Assert.Equal(mine.Steps.Select(x => CookText.Clause(x.Text)), Texts(theirs, "clauses"));
            Assert.DoesNotContain(mine.Steps, x => x.Text.Contains('{') || x.Text.Contains('}'));
            Assert.Equal(mine.Ingredients.Select(x => CookText.ScaledFrom(x, mine.Scale)), Texts(theirs, "from"));
        }

        await page.Context.CloseAsync();
    }

    [Theory, MemberData(nameof(Homes))]
    public async Task The_phone_cooks_a_whole_meal_as_the_server_does(int ovenHeats, int airFryerHeats)
    {
        var heats = new HeatingUp(ovenHeats, airFryerHeats);
        var page = await fixture.SignInAsync("aubrey");
        await page.GotoAsync(fixture.BaseUrl + "/mise/_assets/offline-cook.html");
        Recipe Named(string title, Recipe recipe) { recipe.Id = recipe.Title = title; return recipe; }
        var sauce = Named("Pepper sauce", Recipe("", 5, 0, Step("Melt the onion."), Step("Simmer the stock.", StepTimingKind.Fixed, 12)));
        var mash = Named("Mash", Recipe("", 0, 40, Step("Boil the potatoes.", StepTimingKind.Fixed, 20), Step("Mash.", StepTimingKind.Fixed, 12)));
        var veg = Named("Vegetables", Recipe("", 0, 0, Heat(Step("In with it.", StepTimingKind.Fixed, 30), Appliance.Oven, 0), Heat(Step("Crisp.", StepTimingKind.Fixed, 30), Appliance.Oven, 200),
            Heat(Step("Zucchini.", StepTimingKind.Fixed, 15), Appliance.AirFryer, 180)));
        var pie = Named("Pie", Recipe("", 0, 0, Heat(Step("Bake.", StepTimingKind.Fixed, 70), Appliance.Oven, 190)));
        var mains = Cases(heats).Where(c => c.Servings is 0 or 7).ToList();
        var asked = new JsonArray([.. mains.Select(c => new JsonObject
        {
            ["recipe"] = JsonNode.Parse(Json.Format(c.Recipe)), ["profile"] = c.Profile is null ? null : JsonNode.Parse(Json.Format(c.Profile)), ["servings"] = c.Servings,
            ["grams"] = c.WeightGrams, ["doneness"] = JsonNode.Parse(Json.Format(new PlanRoastRequest { Doneness = c.Doneness }))!["doneness"]!.DeepClone(),
            ["serve"] = c.ServeTime?.ToUnixTimeMilliseconds(), ["start"] = c.StartTime?.ToUnixTimeMilliseconds(),
            ["picks"] = c.Picks is null ? null : JsonNode.Parse(Json.Format(c.Picks)),
        })]);
        var dishes = new JsonArray([.. new[] { sauce, mash, veg, pie }.Select(r => new JsonObject { ["recipe"] = JsonNode.Parse(Json.Format(r)), ["profile"] = null, ["servings"] = 6 })]);
        var answered = JsonDocument.Parse(await page.EvaluateAsync<string>(
            """
            ([asked, dishes, ways]) => {
              const c = window.miseCalc;
              c.use(JSON.parse(ways));
              return JSON.stringify(JSON.parse(asked).map((input) => {
                const p = c.together(input, JSON.parse(dishes));
                return { plan: p, rows: c.rows(p, input.profile).map((r) => `${r.time}|${r.title}|${r.sub}|${r.minutes}`), scale: c.scaleText(p), from: p.ingredients.map((i, n) => c.scaledFrom(i, c.scaleOf(p, n))), clashes: p.clashes.map((x) => c.clashText(x)) };
              }));
            }
            """, new object[] { asked.ToJsonString(), dishes.ToJsonString(), Ways(heats) })).RootElement;
        for (var i = 0; i < mains.Count; i++)
        {
            var mine = CookPlanner.Together(mains[i], [.. new[] { sauce, mash, veg, pie }.Select(r => mains[i] with { Recipe = r, Profile = null, Servings = 6, WeightGrams = 0, Doneness = Doneness.Unspecified, Picks = null })]);
            var phone = JsonParser.Default.Parse<CookPlan>(answered[i].GetProperty("plan").GetRawText());
            Assert.True(mine.Equals(phone), $"case {i}\n{Apart(mine, phone)}");
            Assert.Equal(CookPlanText.Rows(mine, mains[i].Profile, Zone).Select(r => $"{r.Time}|{r.Title}|{r.Sub}|{r.Minutes}"), Texts(answered[i], "rows"));
            Assert.Equal(mine.Clashes.Select(x => CookPlanText.ClashText(x, Zone)), Texts(answered[i], "clashes"));
            Assert.Equal(CookPlanText.Scale(mine), answered[i].GetProperty("scale").GetString());
            Assert.Equal(mine.Ingredients.Select((x, n) => CookText.ScaledFrom(x, CookText.ScaleOf(mine, n))), Texts(answered[i], "from"));
        }

        await page.Context.CloseAsync();
    }

    [Theory, MemberData(nameof(Homes))]
    public async Task The_phone_cooks_a_meal_with_a_roast_dish_as_the_server_does(int ovenHeats, int airFryerHeats)
    {
        var heats = new HeatingUp(ovenHeats, airFryerHeats);
        var page = await fixture.SignInAsync("aubrey");
        await page.GotoAsync(fixture.BaseUrl + "/mise/_assets/offline-cook.html");
        Recipe Named(string title, Recipe recipe) { recipe.Id = recipe.Title = title; return recipe; }
        var sauce = Named("Pepper sauce", Recipe("", 5, 0, Step("Melt the onion."), Step("Simmer the stock.", StepTimingKind.Fixed, 12)));
        // A roast of its own beside the main, kept weighed on its planned dish (MealEntry.weight_grams).
        var lamb = Named("Lamb", Recipe("beef", 0, 0, Step("Bench it.", StepTimingKind.RoastGuide, stage: RoastStage.Bench), Heat(Step("In it goes.", StepTimingKind.RoastGuide, stage: RoastStage.Oven), Appliance.Oven, 180),
            Step("Rest.", StepTimingKind.RoastGuide, stage: RoastStage.Rest)));
        var lambProfile = Profile("beef", 30, 15, "230°C to brown", 15);
        var veg = Named("Vegetables", Recipe("", 0, 0, Heat(Step("Crisp.", StepTimingKind.Fixed, 30), Appliance.Oven, 200)));
        var mains = Cases(heats).Where(c => c.Servings is 0 or 7 && c.Picks is null).ToList();
        CookPlanInput[] Dishes(CookPlanInput main) =>
        [
            main with { Recipe = sauce, Profile = null, Servings = 6, WeightGrams = 0, Doneness = Doneness.Unspecified, Picks = null },
            main with { Recipe = lamb, Profile = lambProfile, Servings = 6, WeightGrams = 1800, Doneness = Doneness.Rare, Picks = null },
            main with { Recipe = veg, Profile = null, Servings = 6, WeightGrams = 0, Doneness = Doneness.Unspecified, Picks = null },
        ];
        JsonObject Input(CookPlanInput c) => new()
        {
            ["recipe"] = JsonNode.Parse(Json.Format(c.Recipe)), ["profile"] = c.Profile is null ? null : JsonNode.Parse(Json.Format(c.Profile)), ["servings"] = c.Servings,
            ["grams"] = c.WeightGrams, ["doneness"] = JsonNode.Parse(Json.Format(new PlanRoastRequest { Doneness = c.Doneness }))!["doneness"]!.DeepClone(),
            ["serve"] = c.ServeTime?.ToUnixTimeMilliseconds(), ["start"] = c.StartTime?.ToUnixTimeMilliseconds(), ["picks"] = null,
        };
        var asked = new JsonArray([.. mains.Select(c => new JsonObject { ["main"] = Input(c), ["dishes"] = new JsonArray([.. Dishes(c).Select(Input)]) })]);
        var answered = JsonDocument.Parse(await page.EvaluateAsync<string>(
            """
            ([asked, ways]) => {
              const c = window.miseCalc;
              c.use(JSON.parse(ways));
              return JSON.stringify(JSON.parse(asked).map((x) => {
                const p = c.together(x.main, x.dishes);
                return { plan: p, rows: c.rows(p, x.main.profile).map((r) => `${r.time}|${r.title}|${r.sub}|${r.minutes}`), clashes: p.clashes.map((y) => c.clashText(y)) };
              }));
            }
            """, new object[] { asked.ToJsonString(), Ways(heats) })).RootElement;
        for (var i = 0; i < mains.Count; i++)
        {
            var mine = CookPlanner.Together(mains[i], Dishes(mains[i]));
            // The lamb's oven is followed: on for it, or already there for the main's roast (or a clash with it).
            if (mains[i].Profile is null) Assert.Contains(mine.Heat, h => h.Dish == "Lamb");
            var phone = JsonParser.Default.Parse<CookPlan>(answered[i].GetProperty("plan").GetRawText());
            Assert.True(mine.Equals(phone), $"case {i}\n{Apart(mine, phone)}");
            Assert.Equal(CookPlanText.Rows(mine, mains[i].Profile, Zone).Select(r => $"{r.Time}|{r.Title}|{r.Sub}|{r.Minutes}"), Texts(answered[i], "rows"));
            Assert.Equal(mine.Clashes.Select(x => CookPlanText.ClashText(x, Zone)), Texts(answered[i], "clashes"));
        }

        await page.Context.CloseAsync();
    }

    private static RecipeStep Wait(string text, int minutes, int shortest, int longest, string name = "") => new()
    {
        Text = text, Timing = new StepTiming { Kind = StepTimingKind.LongWait, WaitMinutes = minutes, ShortestMinutes = shortest, LongestMinutes = longest, PartName = name, WaitPlace = WaitPlace.Fridge },
    };

    /// <summary>Cooking that goes over days (ADR-0011): each part's day and time, what's been done, what was moved, in zones whose clocks change.</summary>
    [Theory, InlineData("Australia/Brisbane"), InlineData("Australia/Melbourne")]
    public async Task The_phone_places_the_parts_of_a_long_cook_as_the_server_does(string zoneName)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneName);
        var page = await fixture.SignInAsync("aubrey");
        await page.GotoAsync(fixture.BaseUrl + "/mise/_assets/offline-cook.html");
        const int day = 1440;
        Recipe Named(string title, Recipe recipe) { recipe.Id = recipe.Title = title; return recipe; }
        var recipes = new (Recipe Recipe, RoastProfile? Profile)[]
        {
            (Named("Pizza", Recipe("", 30, 10, Step("Mix."), Step("Rest.", StepTimingKind.Fixed, 80), Wait("Into the fridge.", 3 * day, 2 * day, 3 * day, "Make the dough"), Step("Out.", StepTimingKind.Fixed, 120),
                Heat(Step("Bake.", StepTimingKind.Fixed, 10), Appliance.Oven, 250))), null),
            (Named("Bread", Recipe("", 0, 0, Step("Feed.", StepTimingKind.Fixed, 10), Wait("Leave it.", day, 18 * 60, 30 * 60), Heat(Step("Try the oven.", StepTimingKind.Fixed, 60), Appliance.Oven, 180),
                Wait("Prove.", 2 * day, 12 * 60, 4 * day, "Mix"), Heat(Step("Bake.", StepTimingKind.Fixed, 45), Appliance.Oven, 230))), null),
            (Named("Turkey", Recipe("turkey", 20, 0, Step("Brine it."), Wait("Leave it.", 36 * 60, 36 * 60, 36 * 60), Step("Roast.", StepTimingKind.RoastGuide, stage: RoastStage.Oven), Step("Rest.", StepTimingKind.RoastGuide, stage: RoastStage.Rest))),
                Profile("turkey", 30, 20, "220°C to brown", 20)),
            (Named("Gravlax", Recipe("", 15, 5000, Step("Cure."), Wait("Leave it.", 100 * 60, 8 * 60, 5 * day))), null),
        };
        // Amounts in a step's words are said for the servings, in whichever part it is.
        recipes[1].Recipe.Ingredients.Add(new Ingredient { Name = "strong flour", Quantity = 500, Unit = "g", SecondQuantity = 4, SecondUnit = "cups" });
        recipes[1].Recipe.Method[0].Text = "Feed with some {strong flour}.";
        recipes[1].Recipe.Method[4].Text = "Dust with the {strong flour} and bake.";
        var pickles = Named("Pickles", Recipe("", 0, 0, Step("Slice.", StepTimingKind.Fixed, 10), Wait("Pickle.", day, 12 * 60, 4 * day, "Pickles"), Step("Drain.")));
        var salad = Named("Salad", Recipe("", 5, 0, Step("Chop.", StepTimingKind.Fixed, 15)));

        // The same cases every time.
        var random = new Random(133);
        var cases = new List<(CookPlanInput Main, CookPlanInput[] Dishes, CookedSoFar SoFar)>();
        for (var i = 0; i < 400; i++)
        {
            var (recipe, profile) = recipes[i % recipes.Length];
            // Around the days the clocks change in Melbourne.
            var now = new DateTimeOffset(i % 2 == 0 ? new DateTime(2026, 9, 30, 0, 0, 0) : new DateTime(2027, 3, 31, 0, 0, 0), TimeSpan.Zero).AddMinutes(random.Next(3 * day)).AddMilliseconds(random.Next(60_000));
            DateTimeOffset? serve = random.Next(4) == 0 ? null : now.AddMinutes(random.Next(9 * day)).AddSeconds(-now.Second).AddMilliseconds(-now.Millisecond);
            var known = Enumerable.Range(1, 2).Where(_ => random.Next(3) == 0).Select(n => random.Next(2) == 0
                ? new PartKnown(n, DoneAt: now.AddMinutes(-random.Next(3 * day))) : new PartKnown(n, MovedTo: now.AddMinutes(random.Next(-day, 6 * day)))).ToList();
            var from = random.Next(1, 4);
            var main = new CookPlanInput(recipe, profile, i % 3 * 3, profile is null ? 0 : 2600, Doneness.Unspecified, serve, random.Next(2) == 0 || serve is null ? now.AddMinutes(random.Next(60)) : null, now)
            {
                Days = new OverDays { Zone = zone, EarlyAt = new(random.Next(24), random.Next(4) * 15), Known = known, From = from },
            };
            CookPlanInput[] dishes = random.Next(2) == 0 ? [] : [.. new[] { pickles, salad }.Select(r => main with { Recipe = r, Profile = null, WeightGrams = 0, Days = main.Days with { Known = [] } })];
            var done = Enumerable.Range(1, 9).Where(_ => random.Next(4) == 0).ToDictionary(n => n, n => now.AddMinutes(-random.Next(2 * day)));
            cases.Add((main, dishes, new CookedSoFar(from, done, main.StartTime)));
        }

        JsonObject Input(CookPlanInput c) => new()
        {
            ["recipe"] = JsonNode.Parse(Json.Format(c.Recipe)), ["profile"] = c.Profile is null ? null : JsonNode.Parse(Json.Format(c.Profile)), ["servings"] = c.Servings, ["grams"] = c.WeightGrams,
            ["doneness"] = "DONENESS_UNSPECIFIED", ["serve"] = c.ServeTime?.ToUnixTimeMilliseconds(), ["start"] = c.StartTime?.ToUnixTimeMilliseconds(), ["now"] = c.Now.ToUnixTimeMilliseconds(),
            ["from"] = c.Days.From, ["earlyAt"] = c.Days.EarlyAt.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture),
            ["known"] = new JsonArray([.. c.Days.Known.Select(k => new JsonObject { ["number"] = k.Number, ["doneAt"] = k.DoneAt?.ToUnixTimeMilliseconds(), ["movedTo"] = k.MovedTo?.ToUnixTimeMilliseconds() })]),
        };
        var asked = new JsonArray([.. cases.Select(c => new JsonObject
        {
            ["main"] = Input(c.Main), ["dishes"] = new JsonArray([.. c.Dishes.Select(Input)]),
            ["sofar"] = new JsonObject
            {
                ["startPart"] = c.SoFar.StartPart, ["startedAt"] = c.SoFar.StartedAt?.ToUnixTimeMilliseconds(),
                ["waitsDone"] = new JsonObject(c.SoFar.WaitsDone.Select(w => KeyValuePair.Create(w.Key.ToString(System.Globalization.CultureInfo.InvariantCulture), (JsonNode?)w.Value.ToUnixTimeMilliseconds()))),
            },
        })]);
        var answered = JsonDocument.Parse(await page.EvaluateAsync<string>(
            """
            ([asked, ways, zone]) => {
              const c = window.miseCalc;
              c.use(JSON.parse(ways));
              c.setZone(zone);
              const said = (p, input) => ({ plan: p, rows: c.rows(p, input.profile).map((r) => `${r.day}|${r.time}|${r.title}|${r.sub}`), summary: c.summary(p, input.now), late: c.lateWarning(p, input.now) });
              return JSON.stringify(JSON.parse(asked).map((x) => ({ alone: said(c.together(x.main, x.dishes), x.main), carried: said(c.carryOn(x.main, x.dishes, x.sofar), x.main) })));
            }
            """, new object[] { asked.ToJsonString(), Ways(HeatingUp.Usual), zoneName })).RootElement;

        for (var i = 0; i < cases.Count; i++)
        {
            var (main, dishes, sofar) = cases[i];
            foreach (var (mine, theirs) in new[] { (CookPlanner.Together(main, dishes), answered[i].GetProperty("alone")), (CookPlanner.Together(main, dishes, sofar), answered[i].GetProperty("carried")) })
            {
                var phone = JsonParser.Default.Parse<CookPlan>(theirs.GetProperty("plan").GetRawText());
                Assert.True(mine.Equals(phone), $"case {i}: {main.Recipe.Title} from {main.Days.From} now {main.Now} serve {main.ServeTime} start {main.StartTime} known {string.Join(" ", main.Days.Known)}\nserver {mine}\nphone  {phone}");
                Assert.Equal(CookPlanText.Rows(mine, main.Profile, zone).Select(r => $"{r.Day}|{r.Time}|{r.Title}|{r.Sub}"), Texts(theirs, "rows"));
                Assert.Equal(CookPlanText.Summary(mine, zone, DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(main.Now, zone).DateTime)), theirs.GetProperty("summary").GetString());
                Assert.Equal(CookPlanText.LateWarning(mine, main.Now, zone), theirs.GetProperty("late").GetString());
            }
        }

        await page.Context.CloseAsync();
    }

    /// <summary>Cooked ahead (ADR-0019): which waits are left, and that it's ready, not eaten.</summary>
    [Fact]
    public async Task The_phone_folds_the_waits_of_what_is_cooked_ahead_as_the_server_does()
    {
        var page = await fixture.SignInAsync("aubrey");
        await page.GotoAsync(fixture.BaseUrl + "/mise/_assets/offline-cook.html");
        var random = new Random(19);
        RecipeStep Any() => random.Next(6) switch
        {
            0 => Wait("Leave it.", 1440, 600, 2880, "Part"), 1 => Heat(Step("Bake.", StepTimingKind.Fixed, 30), Appliance.Oven, 200), 2 => Step("Simmer.", StepTimingKind.Fixed, 20),
            3 => Heat(Step("Warm it."), Appliance.AirFryer, 0), 4 => Step("Roast.", StepTimingKind.RoastGuide, stage: RoastStage.Oven), _ => Step("Stir."),
        };
        var recipes = Enumerable.Range(0, 300).Select(_ => Recipe("", 0, 0, [.. Enumerable.Range(0, random.Next(1, 8)).Select(_ => Any())])).ToList();
        var phone = JsonDocument.Parse(await page.EvaluateAsync<string>("(all) => JSON.stringify(JSON.parse(all).map((r) => window.miseCalc.cookedAhead(r).method.map((s) => s.timing.kind)))",
            new JsonArray([.. recipes.Select(r => JsonNode.Parse(Json.Format(r)))]).ToJsonString())).RootElement;
        for (var i = 0; i < recipes.Count; i++)
        {
            Assert.Equal(CookedAhead.Of(recipes[i]).Method.Select(s => JsonNode.Parse(Json.Format(s.Timing))!["kind"]!.GetValue<string>()), phone[i].EnumerateArray().Select(k => k.GetString()!));
        }

        var now = new DateTimeOffset(2026, 12, 20, 4, 0, 0, TimeSpan.Zero);
        var plan = CookPlanner.Plan(new CookPlanInput(Recipe("", 10, 0, Step("Bake.", StepTimingKind.Fixed, 60)), null, 4, 0, Doneness.Unspecified, now.AddMinutes(30), null, now));
        var said = await page.EvaluateAsync<string[]>("([plan, now]) => { const c = window.miseCalc, p = JSON.parse(plan); return [c.summary(p, now, true), c.lateWarning(p, now, true), c.rows(p, null, true).pop().title]; }",
            new object[] { Json.Format(plan), now.ToUnixTimeMilliseconds() });
        Assert.Equal([CookPlanText.Summary(plan, Zone, new DateOnly(2026, 12, 20), ahead: true), CookPlanText.LateWarning(plan, now, Zone, ahead: true), CookPlanText.Rows(plan, null, Zone, ahead: true)[^1].Title], said);
        await page.Context.CloseAsync();
    }

    /// <summary>Pizza (ADR-0016): dough by area, the toppings' step where the server puts it, and sizes as the home says them.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task The_phone_cooks_pizza_as_the_server_does(bool inches)
    {
        var page = await fixture.SignInAsync("aubrey");
        await page.GotoAsync(fixture.BaseUrl + "/mise/_assets/offline-cook.html");
        const int day = 1440;
        Recipe Dough(int bases, int mm, params RecipeStep[] steps)
        {
            var dough = Recipe("", 0, 0, steps);
            (dough.Title, dough.Bases, dough.BaseMm) = ("Slow dough", bases, mm);
            return dough;
        }

        var doughs = new[]
        {
            Dough(4, 300, Step("Mix the {bread flour} and {yeast}.", StepTimingKind.Fixed, 20), Wait("Into the fridge.", 3 * day, 2 * day, 3 * day, "Make the dough"), Step("Divide into {count}, roll each to {size}.", StepTimingKind.Fixed, 20),
                Step("Add the toppings."), Heat(Step("Bake.", StepTimingKind.Fixed, 10), Appliance.Oven, 250)),
            Dough(3, 250, Step("Knead, and divide into {count} equal pieces.", StepTimingKind.Fixed, 10), Heat(Step("Bake the bases.", StepTimingKind.Fixed, 5), Appliance.Oven, 220), Heat(Step("Top each and bake again.", StepTimingKind.Fixed, 8), Appliance.Oven, 250), Step("Serve.")),
            Dough(2, 330, Step("Stretch it out on a tray.", StepTimingKind.Fixed, 5), Step("Cook until golden."), Step("Rest.")),
            Dough(0, 0, Step("Mix."), Step("Finish.")),
            Dough(6, 230, Step("Mix and divide into {count}.", StepTimingKind.Fixed, 5), Wait("Leave it.", day, 0, 0, "Dough")),
        };
        // Photos go by the recipe's own steps, whatever is put in between.
        doughs[0].Id = "dough";
        doughs[0].Photos.Add([new RecipePhoto { Id = "main" }, .. Enumerable.Range(1, 5).Select(n => new RecipePhoto { Id = $"p{n}", StepNumber = n })]);
        // An ingredient of just that name keeps it.
        doughs[2].Method.Insert(0, Step("Add {count}, then roll to {size}."));
        doughs[2].Ingredients.Add(Line(2, "cup", "count"));
        Ingredient[] toppings = [Line(80, "g", "tomato passata"), Line(1.0 / 3, "cup", "cherry tomatoes"), Line(1, "tbsp", 20, "ml", "olive oil"), Line(null, "", "basil")];
        var kinds = new[]
        {
            new[] { new PizzaKind("Margherita", 2, 300, toppings), new PizzaKind("Plain", 1, 300, []), new PizzaKind("Small", 3, 205, toppings[..2]) },
            [new PizzaKind("Only one", 1, 280, toppings[1..])],
            [new PizzaKind("Plain", 7, 300, [])],
        };
        var salad = Recipe("", 5, 0, Step("Chop the onion.", StepTimingKind.Fixed, 15));
        (salad.Id, salad.Title) = ("salad", "Salad");
        var cases = (from dough in doughs from some in kinds from size in new[] { 230, 300, 356 } from dish in new[] { false, true } from serve in new[] { 0, 6 * 60, 5 * day }
            select (Input: new CookPlanInput(dough, null, 0, 0, Doneness.Unspecified, serve == 0 ? null : Now.AddMinutes(serve), serve == 0 ? Now : null, Now)
            {
                Inches = inches, Days = new OverDays { Zone = Zone, EarlyAt = new(18, 0) },
            }, Size: size, Kinds: some, Dish: dish)).ToList();

        JsonObject Asked(CookPlanInput c) => new()
        {
            ["recipe"] = JsonNode.Parse(Json.Format(c.Recipe)), ["servings"] = 0, ["serve"] = c.ServeTime?.ToUnixTimeMilliseconds(), ["start"] = c.StartTime?.ToUnixTimeMilliseconds(), ["now"] = c.Now.ToUnixTimeMilliseconds(), ["earlyAt"] = "18:00",
        };
        var asked = new JsonArray([.. cases.Select(c => new JsonObject
        {
            ["main"] = Asked(c.Input), ["dish"] = c.Dish ? Asked(c.Input with { Recipe = salad }) : null,
            ["pizza"] = new JsonObject
            {
                ["sizeMm"] = c.Size,
                ["pizzas"] = new JsonArray([.. c.Kinds.Select(k => JsonNode.Parse(Json.Format(new Contracts.Plans.V1.Pizza { Name = k.Name, Count = k.Count, WrittenMm = k.WrittenMm, Toppings = { k.Toppings } })))]),
            },
        })]);
        var ways = JsonNode.Parse(Ways(HeatingUp.Usual))!;
        ways["inches"] = inches;
        var answered = JsonDocument.Parse(await page.EvaluateAsync<string>(
            """
            ([asked, ways]) => {
              const c = window.miseCalc;
              c.use(JSON.parse(ways));
              return JSON.stringify(JSON.parse(asked).map((x) => {
                const p = c.together(c.pizza(x.main, x.pizza), x.dish ? [x.dish] : []);
                return { plan: p, scale: c.scaleText(p), scales: p.ingredients.map((_, i) => String(c.scaleOf(p, i))) };
              }));
            }
            """, new object[] { asked.ToJsonString(), ways.ToJsonString() })).RootElement;

        for (var i = 0; i < cases.Count; i++)
        {
            var (input, size, some, dish) = cases[i];
            var mine = CookPlanner.Together(PizzaCook.Of(input, size, some), dish ? [input with { Recipe = salad }] : []);
            var phone = JsonParser.Default.Parse<CookPlan>(answered[i].GetProperty("plan").GetRawText());
            Assert.True(mine.Equals(phone), $"case {i}: {size} of {input.Recipe.Bases} at {input.ServeTime}\nserver {mine}\nphone  {phone}");
            Assert.Equal(CookPlanText.Scale(mine), answered[i].GetProperty("scale").GetString());
            Assert.Equal(mine.Ingredients.Select((_, n) => CookText.ScaleOf(mine, n).ToString("R", System.Globalization.CultureInfo.InvariantCulture)), Texts(answered[i], "scales"));
        }

        // A dough by itself: its own size, and as many bases as the servings come to. Its ways are said again: the page reads the home's as it
        // opens (offline-cook.js), and on a busy machine they arrive between the two.
        var alone = (from dough in doughs from servings in new[] { 0, 1, 3, 4, 7, 10 }
            select new CookPlanInput(dough, null, servings, 0, Doneness.Unspecified, Now.AddMinutes(5 * day), null, Now) { Inches = inches, Days = new OverDays { Zone = Zone, EarlyAt = new(18, 0) } }).ToList();
        var said = JsonDocument.Parse(await page.EvaluateAsync<string>("([asked, ways]) => { window.miseCalc.use(JSON.parse(ways)); return JSON.stringify(JSON.parse(asked).map(x => window.miseCalc.plan(x).steps.map(s => s.text))); }",
            new object[] { new JsonArray([.. alone.Select(c => { var ask = Asked(c); ask["servings"] = c.Servings; return ask; })]).ToJsonString(), ways.ToJsonString() })).RootElement;
        for (var i = 0; i < alone.Count; i++)
            Assert.Equal(CookPlanner.Plan(alone[i]).Steps.Select(s => s.Text), said[i].EnumerateArray().Select(t => t.GetString()));

        await page.Context.CloseAsync();
    }

    /// <summary>A meal made of parts (ADR-0017): what goes on after the oven, what's for everyone, and several with no size.</summary>
    [Fact]
    public async Task The_phone_cooks_a_meal_of_parts_as_the_server_does()
    {
        var page = await fixture.SignInAsync("aubrey");
        await page.GotoAsync(fixture.BaseUrl + "/mise/_assets/offline-cook.html");
        static Ingredient For(MealPartKind part, Ingredient line, bool atTable = false, string recipe = "", bool make = false)
        {
            line.Meal = new MealLine { Part = part, AtTable = atTable, RecipeId = recipe, Make = make };
            return line;
        }

        var dough = Recipe("", 0, 0, Step("Mix and divide into {count}.", StepTimingKind.Fixed, 10), Wait("Into the fridge.", 4320, 2880, 4320, "Make the dough"), Step("Add the toppings."), Heat(Step("Bake.", StepTimingKind.Fixed, 10), Appliance.Oven, 250));
        (dough.Title, dough.Bases, dough.BaseMm) = ("Slow dough", 4, 300);
        // The oven heated in a step of its own, and a bake that doesn't name it.
        var heated = Recipe("", 0, 0, Step("Mix.", StepTimingKind.Fixed, 10), Heat(Step("Heat the oven."), Appliance.Oven, 250), Step("Add the toppings."), Step("Into the oven until it's brown.", StepTimingKind.Fixed, 10), Step("Out of the oven, slice."));
        (heated.Title, heated.Bases, heated.BaseMm) = ("Quick dough", 4, 300);
        var recipes = new[]
        {
            heated, dough, Recipe("", 4, 0, Step("Fry the {onion}.", StepTimingKind.Fixed, 15), Step("Serve.")), Recipe("", 6, 0, Step("Mix."), Wait("Leave it.", 1440, 0, 0, "Marinade")),
        };
        PizzaKind[] kinds =
        [
            new("House", 2, 300, [Line(80, "g", "mozzarella"), For(MealPartKind.Garnish, Line(6, "", "basil leaves")), For(MealPartKind.Garnish, Line(1, "tbsp", "pesto"), recipe: "pesto", make: true)]),
            new("Ham", 1, 230, [For(MealPartKind.Sauce, Line(60, "g", "tomato sauce"), recipe: "sauce", make: true), Line(40, "g", "ham")]), new("Plain", 3, 0, []),
        ];
        Ingredient[][] all =
        [
            [], [For(MealPartKind.Filling, Line(50, "g", "cheese"))], [For(MealPartKind.Garnish, Line(1, "", "lime"))], [For(MealPartKind.Filling, Line(50, "g", "corn"), atTable: true), For(MealPartKind.Garnish, Line(2, "g", "coriander"), atTable: true)],
            [For(MealPartKind.Side, Line(100, "g", "chips")), For(MealPartKind.Garnish, Line(1, "", "lime")), For(MealPartKind.Sauce, Line(30, "g", "salsa"), atTable: true), For(MealPartKind.Side, Line(1, "", "slaw"), recipe: "slaw", make: true)],
        ];
        var cases = (from recipe in recipes from lines in all from size in new int?[] { null, 0, 230 } from each in new[] { "", "burger", "sandwich", "potato" } from own in new[] { true, false }
            select (Recipe: recipe, Meal: new MealToCook(size, size is null ? [] : kinds, [.. lines.Where(l => !Mise.Server.Plans.MealLines.IsDish(l))], "Our night", each, own, 5), Lines: lines)).ToList();

        var asked = new JsonArray([.. cases.Select(c => (JsonNode)new JsonObject
        {
            ["main"] = new JsonObject
            {
                ["recipe"] = JsonNode.Parse(Json.Format(c.Recipe)), ["servings"] = 5, ["serve"] = Now.AddMinutes(7200).ToUnixTimeMilliseconds(), ["now"] = Now.ToUnixTimeMilliseconds(), ["earlyAt"] = "18:00",
            },
            ["entry"] = new JsonObject
            {
                ["recipeTitle"] = "Our night", ["recipeId"] = c.Meal.Own ? "main" : "", ["lines"] = new JsonArray([.. c.Lines.Select(l => JsonNode.Parse(Json.Format(l)))]),
                ["pizza"] = c.Meal.SizeMm is not { } mm ? null : new JsonObject
                {
                    ["sizeMm"] = mm, ["each"] = c.Meal.Each,
                    ["pizzas"] = new JsonArray([.. c.Meal.Kinds.Select(k => JsonNode.Parse(Json.Format(new Contracts.Plans.V1.Pizza { Name = k.Name, Count = k.Count, WrittenMm = k.WrittenMm, Toppings = { k.Toppings } })))]),
                },
            },
        })]);
        var answered = JsonDocument.Parse(await page.EvaluateAsync<string>(
            """
            ([asked, ways]) => {
              const c = window.miseCalc;
              c.use(JSON.parse(ways));
              return JSON.stringify(JSON.parse(asked).map((x) => { const p = c.plan(c.pizza(x.main, c.mealOf(x.entry, 5))); return { plan: p, scale: c.scaleText(p), on: (x.entry.pizza ? x.entry.pizza.pizzas : []).map((k) => c.onText(k.toppings || [])) }; }));
            }
            """, new object[] { asked.ToJsonString(), Ways(HeatingUp.Usual) })).RootElement;

        for (var i = 0; i < cases.Count; i++)
        {
            var (recipe, meal, _) = cases[i];
            var mine = CookPlanner.Plan(PizzaCook.Of(new CookPlanInput(recipe, null, 5, 0, Doneness.Unspecified, Now.AddMinutes(7200), null, Now) { Days = new OverDays { Zone = Zone, EarlyAt = new(18, 0) } }, meal));
            var phone = JsonParser.Default.Parse<CookPlan>(answered[i].GetProperty("plan").GetRawText());
            Assert.True(mine.Equals(phone), $"case {i}: {meal.SizeMm} {meal.Each} {recipe.Title}\nserver {mine}\nphone  {phone}");
            Assert.Equal(CookPlanText.Scale(mine), answered[i].GetProperty("scale").GetString());
            Assert.Equal(meal.Kinds.Select(k => MealChoiceText.On(k.Toppings)), Texts(answered[i], "on"));
        }

        await page.Context.CloseAsync();
    }

    /// <summary>Whether Finish asks first, either side of when it starts to.</summary>
    [Fact]
    public async Task Finishing_early_is_the_same_on_the_phone()
    {
        var page = await fixture.SignInAsync("aubrey");
        await page.GotoAsync(fixture.BaseUrl + "/mise/_assets/offline-cook.html");
        foreach (var asks in new[] { 0, 30, 90 })
        {
            int[] before = [-60, 0, 29, 30, 31, 89, 90, 600];
            var plans = before.Select(m => new CookPlan { ServeTime = Google.Protobuf.WellKnownTypes.Timestamp.FromDateTimeOffset(Now.AddMinutes(m)) }).ToList();
            var phone = await page.EvaluateAsync<bool[]>(
                "([plans, now, ways]) => { const c = window.miseCalc; c.use(JSON.parse(ways)); return JSON.parse(plans).map((p) => c.early(p, now)); }",
                new object[] { "[" + string.Join(",", plans.Select(p => Json.Format(p))) + "]", Now.ToUnixTimeMilliseconds(), (CookWays.Usual with { FinishAsks = asks }).ToJson().ToJsonString() });
            Assert.Equal(plans.Select(p => CookSessionModel.Early(new CookSession { Plan = p }, Now, asks)), phone);
        }

        await page.Context.CloseAsync();
    }

    /// <summary>How many a planned meal, and what's for everyone at it, is cooked for.</summary>
    [Fact]
    public async Task A_planned_meal_is_cooked_for_as_many_on_the_phone()
    {
        var page = await fixture.SignInAsync("aubrey");
        await page.GotoAsync(fixture.BaseUrl + "/mise/_assets/offline-cook.html");
        var cases = (from asked in new[] { 4, 16 } from extra in new[] { 0, 4 } from later in new[] { 0, 2, 97 } from batch in new[] { false, true } from eaters in new[] { 4, 5 } from own in new int?[] { null, 0, 2, 98 }
            select (asked, extra, later, batch, eaters, own)).ToList();
        // own 0: a dish with no servings of its own.
        var answered = JsonDocument.Parse(await page.EvaluateAsync<string>(
            "asked => JSON.stringify(JSON.parse(asked).map((m) => { const a = window.miseCalc.cookedFor(m); return [a.servings, a.lines]; }))",
            new JsonArray([.. cases.Select(c => (JsonNode)new JsonObject
            {
                ["asked"] = c.asked, ["extra"] = c.extra, ["later"] = c.later, ["byBatch"] = c.batch, ["eaters"] = c.eaters,
                ["own"] = c.own is not { } own ? null : new JsonObject { ["servings"] = own == 0 ? null : own, ["extra"] = 3, ["later"] = 1 },
            })]).ToJsonString())).RootElement;
        for (var i = 0; i < cases.Count; i++)
        {
            var c = cases[i];
            Assert.Equal(c.own is not { } own ? c.asked + c.extra + c.later : CookedFor.Dish(own == 0 ? null : own, c.asked, 3, 1), answered[i][0].GetInt32());
            Assert.Equal(CookedFor.Lines(c.asked, c.batch, c.eaters, c.later), answered[i][1].GetInt32());
        }

        await page.Context.CloseAsync();
    }

    /// <summary>Every size an amount can be, in units that change with it and units that don't.</summary>
    [Fact]
    public async Task Typed_batches_are_read_the_same()
    {
        var page = await fixture.SignInAsync("aubrey");
        await page.GotoAsync(fixture.BaseUrl + "/mise/_assets/offline-cook.html");
        string[] typed = ["½", "1½", "1 ½", "1/2", "1 1/2", "0.75", "0,75", "2", "0.3", "0.01", "99999", "⅔", "a few", "-1", "0", "", "1/0"];
        foreach (var serves in new[] { 4, 5, 8, 60 })
        {
            var theirs = JsonDocument.Parse(await page.EvaluateAsync<string>("([typed, serves]) => JSON.stringify(typed.map((t) => window.miseCalc.batchServings(t, { servings: serves })))", new object[] { typed, serves })).RootElement;
            Assert.Equal(typed.Select(t => $"{t}: {Batches.Asked(Batches.Other, t, serves) ?? 0}"), typed.Zip(theirs.EnumerateArray(), (t, n) => $"{t}: {n.GetInt32()}"));
        }
    }

    [Fact]
    public async Task Amounts_are_said_the_same()
    {
        var page = await fixture.SignInAsync("aubrey");
        await page.GotoAsync(fixture.BaseUrl + "/mise/_assets/offline-cook.html");
        double[] sizes =
        [
            0.00001, .. Enumerable.Range(1, 400).Select(n => n / 10000d), .. Enumerable.Range(1, 2400).Select(n => n / 200d), .. Enumerable.Range(1, 60).Select(n => n / 7d),
            .. Enumerable.Range(1, 60).Select(n => n / 3d), 12.5, 13.5, 333.33, 999.4, 999.5, 999.9, 1000, 1004.9, 1005, 1015, 1125, 1250, 1575, 12345,
        ];
        string[] units = ["", "g", "ml", "cup", "cups", "Clove", "slice", "sachet", "bunch", "leaf", "tsp", "kg", "constructor"];
        var theirs = JsonDocument.Parse(await page.EvaluateAsync<string>("([sizes, units]) => JSON.stringify(units.map((u) => sizes.map((s) => window.miseCalc.amountOf(s, u))))", new object[] { sizes, units })).RootElement;

        for (var u = 0; u < units.Length; u++)
            Assert.Equal(sizes.Select(s => $"{s:R}: {AmountText.Of(s, units[u])}"), theirs[u].EnumerateArray().Select((said, i) => $"{sizes[i]:R}: {said.GetString()}"));

        await page.Context.CloseAsync();
    }

    /// <summary>However roasts are liked, both choose the same from what a guide offers.</summary>
    [Fact]
    public async Task The_phone_and_the_server_like_a_roast_the_same()
    {
        var page = await fixture.SignInAsync("aubrey");
        await page.GotoAsync(fixture.BaseUrl + "/mise/_assets/offline-cook.html");
        RoastProfile Guide(params Doneness[] offered)
        {
            var guide = new RoastProfile { Id = "g" };
            guide.Timings.AddRange(offered.Select(d => new RoastTiming { Doneness = d, MinutesPerKg = 20, TargetCoreC = 60 }));
            return guide;
        }

        RoastProfile[] guides = [Guide(Doneness.Rare, Doneness.MediumRare, Doneness.Medium, Doneness.MediumWell, Doneness.WellDone), Guide(Doneness.Medium, Doneness.WellDone), Guide(Doneness.Rare, Doneness.Medium), Guide(Doneness.WellDone), Guide(Doneness.Rare, Doneness.WellDone)];
        foreach (var liked in new[] { Doneness.Unspecified, Doneness.Rare, Doneness.MediumRare, Doneness.Medium, Doneness.MediumWell, Doneness.WellDone })
        foreach (var guide in guides)
        {
            var theirs = await page.EvaluateAsync<string>("([ways, guide]) => { window.miseCalc.use(JSON.parse(ways)); return window.miseCalc.donenessName(window.miseCalc.defaultDoneness(JSON.parse(guide))); }",
                new object[] { (CookWays.Usual with { Liked = liked }).ToJson().ToJsonString(), Json.Format(guide) });
            Assert.Equal(RoastCalculator.DonenessName(RoastCalculator.DonenessOr(guide, liked)), theirs);
        }

        await page.Context.CloseAsync();
    }

    /// <summary>A meal's time on a day the clocks change, before and after they do, at a time that doesn't exist and at one that comes twice.</summary>
    [Theory]
    [InlineData("Australia/Sydney", "2026-10-03", "18:00")]
    [InlineData("Australia/Sydney", "2026-10-04", "18:00")]
    [InlineData("Australia/Sydney", "2026-10-04", "02:30")]
    [InlineData("Australia/Sydney", "2027-04-03", "18:00")]
    [InlineData("Australia/Sydney", "2027-04-04", "02:30")]
    [InlineData("America/New_York", "2026-03-08", "05:00")]
    [InlineData("America/New_York", "2026-03-08", "02:30")]
    [InlineData("America/New_York", "2026-11-01", "01:30")]
    [InlineData("Pacific/Auckland", "2026-09-26", "18:00")]
    [InlineData("Australia/Brisbane", "2026-10-03", "18:00")]
    public async Task A_meal_is_at_the_same_moment_when_the_clocks_change(string zone, string date, string time)
    {
        var page = await fixture.SignInAsync("aubrey");
        await page.GotoAsync(fixture.BaseUrl + "/mise/_assets/offline-cook.html");
        var ours = Mise.Server.Plans.ServeTimes.At(DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture), TimeOnly.Parse(time, System.Globalization.CultureInfo.InvariantCulture), TimeZoneInfo.FindSystemTimeZoneById(zone));
        Assert.Equal(ours.ToUnixTimeMilliseconds(), await page.EvaluateAsync<long>("([zone, date, time]) => { window.miseCalc.setZone(zone); return window.miseCalc.at(date, time); }", new object[] { zone, date, time }));
        await page.Context.CloseAsync();
    }

    [Theory, InlineData("12"), InlineData("24")]
    public async Task Times_are_said_by_the_same_clock(string clock)
    {
        var page = await fixture.SignInAsync("aubrey");
        await page.GotoAsync(fixture.BaseUrl + "/mise/_assets/offline-cook.html");
        using (Wording.For(new Foyer.Tests.Chosen().With(HouseSettings.Clock, clock), default))
        {
            // Midnight, a morning, noon and an evening.
            foreach (var at in new[] { 0, 9 * 60 + 5, 12 * 60, 18 * 60 + 30 }.Select(m => new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.FromHours(10)).AddMinutes(m)))
            {
                Assert.Equal(CookPlanText.Clock(at, Zone), await page.EvaluateAsync<string>("([ways, at]) => { window.miseCalc.use(JSON.parse(ways)); return window.miseCalc.clock(at); }",
                    new object[] { CookWays.Usual.ToJson().ToJsonString(), at.ToUnixTimeMilliseconds() }));
            }
        }

        await page.Context.CloseAsync();
    }

    /// <summary>Where two plans part ways: whole ones are too long to read.</summary>
    private static string Apart(CookPlan mine, CookPlan phone)
    {
        var (server, theirs) = (mine.ToString(), phone.ToString());
        var at = Math.Max(0, server.Zip(theirs).TakeWhile(x => x.First == x.Second).Count() - 150);
        return $"server …{server[at..Math.Min(server.Length, at + 300)]}\nphone  …{theirs[at..Math.Min(theirs.Length, at + 300)]}";
    }

    private static IEnumerable<string?> Texts(JsonElement element, string name) => element.GetProperty(name).EnumerateArray().Select(x => x.GetString());
}
