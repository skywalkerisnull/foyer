namespace Foyer.MadeUp;

/// <summary>Recipes of our own wording, two weeks' meals, a freezer, a pantry and a list to shop from.</summary>
internal static class Kitchen
{
    /// <param name="Minutes">How long it takes, or 0 for as long as it takes.</param>
    /// <param name="Oven">What the oven is set to for it, in degrees.</param>
    internal sealed record Step(string Text, int Minutes = 0, int Oven = 0);
    internal sealed record Recipe(string Title, string About, int Servings, int Prep, int Cook, string[] Tags, string[] Ingredients, Step[] Steps, string Course = "COURSE_MAIN", bool Batch = false);

    internal static readonly Recipe[] Recipes =
    [
        new("Lemon and thyme chicken", "One tray, and the lemon goes sweet at the edges.", 4, 15, 45, ["weeknight", "family favourite"],
            ["8 chicken thighs, bone in", "2 lemons", "6 sprigs thyme", "4 cloves garlic, crushed", "2 tbsp olive oil", "1 red onion, cut in wedges", "1 tsp salt"],
            [new("Mix the oil, garlic, thyme and the juice of one lemon, and turn the chicken in it.", 10), new("Cut the other lemon into wedges and spread everything on a tray, skin up.", 5),
             new("Roast until the skin is golden and the juices run clear.", 40, 200), new("Rest it on the bench under foil.", 5)]),
        new("Crispy potatoes", "Boiled first, then roasted hot.", 4, 10, 55, ["side"], ["1 kg potatoes, peeled", "3 tbsp olive oil", "1 tsp salt", "2 sprigs rosemary"],
            [new("Boil the potatoes in salted water until a knife slides in.", 12), new("Drain, shake them rough in the pot, and tip into the hot oil.", 5), new("Roast, turning once, until crisp all over.", 40, 200)], "COURSE_SIDE"),
        new("Green beans with almonds", "Five minutes, and there are never any left.", 4, 5, 6, ["side", "quick"], ["400 g green beans, trimmed", "30 g flaked almonds, toasted", "20 g butter", "1 lemon"],
            [new("Steam the beans until just tender.", 5), new("Toss with the butter, almonds and a squeeze of lemon.", 2)], "COURSE_SIDE"),
        new("Spaghetti bolognese", "Makes enough to freeze. Better the next day.", 6, 15, 75, ["family favourite", "freezes well"],
            ["500 g beef mince", "1 onion, finely chopped", "2 carrots, grated", "2 cloves garlic, crushed", "2 cans chopped tomatoes", "2 tbsp tomato paste", "500 g spaghetti", "60 g parmesan, grated"],
            [new("Soften the onion, carrot and garlic in a little oil.", 10), new("Brown the mince, breaking it up.", 10), new("Add the tomatoes and paste, and simmer with the lid ajar.", 50), new("Boil the spaghetti and serve with the parmesan.", 12)], Batch: true),
        new("Pumpkin and sage risotto", "Stir, sip, stir.", 4, 15, 35, ["vegetarian", "autumn"], ["600 g pumpkin, diced", "300 g arborio rice", "1 onion, finely chopped", "1.2 L vegetable stock", "10 sage leaves", "50 g butter", "60 g parmesan, grated"],
            [new("Roast the pumpkin until soft at the edges.", 25, 200), new("Soften the onion in half the butter, then toast the rice.", 6), new("Add the hot stock a ladle at a time, stirring.", 20), new("Fold in the pumpkin, sage, parmesan and the rest of the butter.", 3)]),
        new("Fish tacos", "Everyone builds their own.", 4, 20, 10, ["quick", "summer"], ["600 g white fish fillets", "12 small tortillas", "0.25 red cabbage, shredded", "2 limes", "1 avocado", "150 g plain yoghurt", "1 tsp smoked paprika", "1 bunch coriander"],
            [new("Rub the fish with the paprika and a little oil.", 5), new("Fry the fish until it flakes.", 6), new("Warm the tortillas, and put everything on the table.", 4)]),
        new("Zucchini fritters", "What to do with the fourth zucchini this week.", 4, 15, 15, ["vegetarian", "from the garden"], ["3 zucchini, grated", "100 g feta, crumbled", "2 eggs", "75 g plain flour", "3 spring onions, sliced", "150 g plain yoghurt"],
            [new("Salt the zucchini, leave it, then squeeze it dry.", 10), new("Mix with everything but the yoghurt.", 3), new("Fry spoonfuls until brown on both sides.", 12)]),
        new("Beef and barley soup", "A winter soup that's nearly a stew.", 8, 20, 120, ["freezes well", "winter"], ["600 g chuck steak, diced", "150 g pearl barley", "3 carrots, diced", "2 sticks celery, diced", "1 onion, chopped", "2 L beef stock", "2 bay leaves"],
            [new("Brown the beef in batches.", 15), new("Add everything else and simmer until the beef is tender.", 105)], Batch: true),
        new("Chickpea curry", "From the pantry, when nobody went to the shops.", 4, 10, 30, ["vegetarian", "pantry"], ["2 cans chickpeas", "1 can coconut milk", "1 can chopped tomatoes", "1 onion, chopped", "3 cloves garlic, crushed", "1 tbsp ginger, grated", "2 tbsp curry powder", "100 g baby spinach", "300 g basmati rice"],
            [new("Soften the onion, garlic and ginger.", 8), new("Add the curry powder, tomatoes, coconut milk and chickpeas, and simmer.", 20), new("Stir in the spinach and serve with the rice.", 3)]),
        new("Salmon with snow peas and rice", "On the table in twenty minutes.", 4, 5, 15, ["quick"], ["4 salmon fillets", "200 g snow peas", "300 g basmati rice", "2 tbsp soy sauce", "1 tbsp honey", "1 tbsp sesame seeds"],
            [new("Put the rice on.", 15), new("Fry the salmon skin side down, then turn it.", 8), new("Add the snow peas, soy and honey, and let it bubble.", 2)]),
        new("Banana pancakes", "For slow Saturdays.", 4, 5, 15, ["breakfast"], ["2 ripe bananas", "2 eggs", "150 g self-raising flour", "180 ml milk", "1 tsp cinnamon", "20 g butter"],
            [new("Mash the bananas and whisk in the rest.", 5), new("Fry in butter, a few at a time.", 12)]),
        new("Bircher muesli", "Made the night before.", 4, 10, 0, ["breakfast", "make ahead"], ["200 g rolled oats", "300 ml milk", "150 g plain yoghurt", "2 apples, grated", "2 tbsp sultanas"], [new("Stir everything together and leave it in the fridge overnight.")]),
        new("Apple crumble", "Oats in the top, not too sweet.", 6, 15, 40, ["dessert", "winter"], ["6 apples, peeled and sliced", "100 g rolled oats", "80 g plain flour", "80 g butter", "80 g brown sugar", "1 tsp cinnamon"],
            [new("Put the apples in a dish with half the cinnamon.", 5), new("Rub the rest together and scatter over.", 8), new("Bake until the top is brown and the edges bubble.", 40, 180)], "COURSE_DESSERT"),
        new("Vegetable lasagne", "A project, and worth it.", 8, 30, 60, ["vegetarian", "freezes well"], ["1 eggplant, sliced", "2 zucchini, sliced", "2 red capsicums, sliced", "700 g tomato passata", "250 g lasagne sheets", "500 g ricotta", "200 g mozzarella, grated"],
            [new("Roast the vegetables.", 25, 200), new("Layer with the passata, sheets and ricotta, and finish with mozzarella.", 15), new("Bake until bubbling, then let it stand.", 45, 180)], Batch: true),
    ];

    public static async Task FillAsync(Household home, When when)
    {
        var recipes = new Dictionary<string, string>();
        foreach (var r in Recipes)
        {
            var read = await home.PostAsync("Alex", "mise/v1/ingredients:parse", new { lines = r.Ingredients });
            var made = await home.PostAsync("Alex", "mise/v1/recipes", new
            {
                title = r.Title, description = r.About, servings = r.Servings, prepMinutes = r.Prep, cookMinutes = r.Cook, tags = r.Tags, course = r.Course, batchable = r.Batch, ingredients = read["ingredients"]!.DeepClone(),
                method = r.Steps.Select(s => new
                {
                    text = s.Text, celsius = s.Oven, appliance = s.Oven > 0 ? "APPLIANCE_OVEN" : "APPLIANCE_UNSPECIFIED",
                    timing = new { kind = s.Minutes > 0 ? "STEP_TIMING_KIND_FIXED" : "STEP_TIMING_KIND_NONE", minutes = s.Minutes },
                }),
            });
            recipes[r.Title] = (string)made["id"]!;
        }

        foreach (var (name, where, note) in new (string, string, string)[]
        {
            ("Olive oil", "PANTRY", ""), ("Plain flour", "PANTRY", ""), ("Basmati rice", "PANTRY", "The big bag"), ("Chickpeas", "PANTRY", ""), ("Chopped tomatoes", "PANTRY", ""), ("Rolled oats", "PANTRY", ""), ("Soy sauce", "PANTRY", ""),
            ("Honey", "PANTRY", ""), ("Salt", "PANTRY", ""), ("Eggs", "FRIDGE", ""), ("Butter", "FRIDGE", ""), ("Parmesan", "FRIDGE", ""), ("Milk", "FRIDGE", ""), ("Peas", "FREEZER", ""), ("Thyme", "GARDEN", ""), ("Lemons", "GARDEN", "The tree by the fence"),
        })
        {
            await home.PostAsync("Sam", "mise/v1/pantry-items", new { name, location = "PANTRY_LOCATION_" + where, note, inSeason = where == "GARDEN" });
        }

        var batches = new Dictionary<string, string>();
        foreach (var (name, recipe, portions, days) in new (string, string, int, int)[]
        {
            ("Beef and barley soup", "Beef and barley soup", 6, 58), ("Bolognese sauce", "Spaghetti bolognese", 4, 24), ("Vegetable lasagne", "Vegetable lasagne", 3, 41),
        })
        {
            batches[name] = (string)(await home.PostAsync("Alex", "mise/v1/freezer-batches", new { name, recipeId = recipes[recipe], portions, frozenOn = when.Day(-days) }))["id"]!;
        }

        var pizza = (string)(await home.PostAsync("Alex", "mise/v1/takeaway-places", new { name = "Pizza Parliament", note = "Two large and a garlic bread", menuUrl = "https://pizza.example/menu" }))["id"]!;

        async Task<string> PlanAsync(int day, string title, string slot = "DINNER", int freeze = 0, string? with = null, string course = "COURSE_UNSPECIFIED", string at = "", string status = "PLANNED", string who = "Alex") =>
            (string)(await home.PostAsync(who, "mise/v1/meal-entries", new
            {
                date = when.Day(day), slot = "MEAL_SLOT_" + slot, status = "MEAL_ENTRY_STATUS_" + status, kind = "MEAL_KIND_RECIPE", recipeId = recipes[title], extraToFreeze = freeze, withEntryId = with ?? "", course, serveTime = at,
            }))["id"]!;

        // What's been had.
        foreach (var (day, title) in new (int, string)[] { (-5, "Banana pancakes"), (-5, "Fish tacos"), (-4, "Vegetable lasagne"), (-3, "Chickpea curry"), (-2, "Salmon with snow peas and rice"), (-1, "Zucchini fritters") })
        {
            var had = await PlanAsync(day, title, title == "Banana pancakes" ? "BREAKFAST" : "DINNER");
            await home.PostAsync("Alex", $"mise/v1/meal-entries/{had}:cook");
        }

        // Tonight, a meal of three dishes.
        var tonight = await PlanAsync(0, "Lemon and thyme chicken", at: "18:10");
        foreach (var side in (string[])["Crispy potatoes", "Green beans with almonds"]) await PlanAsync(0, side, with: tonight, course: "COURSE_SIDE");
        await PlanAsync(1, "Bircher muesli", "BREAKFAST");
        await home.PostAsync("Alex", "mise/v1/meal-entries", new { date = when.Day(1), slot = "MEAL_SLOT_DINNER", status = "MEAL_ENTRY_STATUS_PLANNED", kind = "MEAL_KIND_TAKEAWAY", takeawayPlaceId = pizza, note = "Two large and a garlic bread" });
        await PlanAsync(2, "Banana pancakes", "BREAKFAST");
        // Nobody has decided about this one yet, and the children have a say.
        await PlanAsync(2, "Vegetable lasagne", status: "CANDIDATE");
        var risotto = await PlanAsync(2, "Pumpkin and sage risotto", status: "CANDIDATE");
        await home.PostAsync("Ella", $"mise/v1/meal-entries/{risotto}:vote");
        await home.PostAsync("Robin", $"mise/v1/meal-entries/{risotto}:vote");
        var bolognese = await PlanAsync(3, "Spaghetti bolognese", freeze: 4, at: "18:00");
        await PlanAsync(3, "Apple crumble", with: bolognese, course: "COURSE_DESSERT");
        await home.PostAsync("Alex", "mise/v1/meal-entries", new { date = when.Day(4), slot = "MEAL_SLOT_LUNCH", status = "MEAL_ENTRY_STATUS_PLANNED", kind = "MEAL_KIND_LEFTOVERS", leftoversOfEntryId = bolognese });
        await home.PostAsync("Alex", "mise/v1/meal-entries", new { date = when.Day(4), slot = "MEAL_SLOT_DINNER", status = "MEAL_ENTRY_STATUS_PLANNED", kind = "MEAL_KIND_FREEZER", freezerBatchId = batches["Beef and barley soup"] });
        await PlanAsync(5, "Salmon with snow peas and rice");
        await PlanAsync(6, "Fish tacos");
        await PlanAsync(7, "Zucchini fritters");

        // Some of the list for the days ahead is in the trolley.
        var week = when.Day(3);
        var list = await home.GetAsync("Sam", $"mise/v1/weeks/{week}/shopping-list");
        var toBuy = list["items"]!.AsArray().Where(i => i!["checked"]?.GetValue<bool>() != true).Select(i => (string)i!["key"]!).ToList();
        foreach (var key in toBuy.Where((_, i) => i % 4 == 1)) await home.PostAsync("Sam", $"mise/v1/weeks/{week}/shopping-list:check", new { key, @checked = true });
    }

    /// <summary>
    /// Tonight's dinner, begun an hour and a half before it's eaten and followed step by step up to now, by two people. It needs a clock that can be put back, so only the pictures have it.
    /// </summary>
    public static async Task CookAsync(Household home, When when, Action<DateTimeOffset> setClock)
    {
        var now = when.At(0, "17:40");
        setClock(when.At(0, "16:50"));
        var entries = (await home.GetAsync("Alex", $"mise/v1/weeks/{when.Day()}"))["entries"]!.AsArray();
        var dinner = entries.First(e => (string)e!["date"]! == when.Day() && (string?)e["recipeTitle"] == "Lemon and thyme chicken")!;
        var session = await home.PostAsync("Alex", "mise/v1/cook-sessions", new { recipeId = (string)dinner["recipeId"]!, mealEntryId = (string)dinner["id"]!, serveTime = when.Said(0, "18:10") });
        var id = (string)session["id"]!;
        await home.PostAsync("Sam", $"mise/v1/cook-sessions/{id}:join");
        var steps = session["plan"]!["steps"]!.AsArray().Where(s => s!["startTime"] is not null).Select(s => (Number: (int)s!["number"]!, Start: DateTimeOffset.Parse((string)s["startTime"]!, System.Globalization.CultureInfo.InvariantCulture),
            Minutes: (int?)s["minutes"] ?? 0, Text: (string)s["text"]!)).OrderBy(s => s.Start).ToList();
        var happens = new List<(DateTimeOffset At, Func<Task> Do)>();
        foreach (var (s, i) in steps.Select((s, i) => (s, i)))
        {
            var who = i % 2 == 0 ? "Alex" : "Sam";
            var ends = s.Start.AddMinutes(s.Minutes);
            if (s.Start > now) continue;
            happens.Add((s.Start, () => home.PostAsync(who, $"mise/v1/cook-sessions/{id}/steps/{s.Number}:claim")));
            if (s.Minutes >= 10) happens.Add((s.Start.AddSeconds(20), () => home.PostAsync(who, $"mise/v1/cook-sessions/{id}/timers:start", new { stepNumber = s.Number })));
            if (ends <= now) happens.Add((ends.AddSeconds(30), () => FinishAsync(who, s.Number)));
        }

        foreach (var (at, act) in happens.OrderBy(h => h.At))
        {
            if (at > when.Now) setClock(at);
            await act();
        }

        async Task FinishAsync(string who, int step)
        {
            var timers = (await home.GetAsync(who, $"mise/v1/cook-sessions/{id}"))["timers"]?.AsArray() ?? [];
            foreach (var timer in timers.Where(t => (int?)t!["stepNumber"] == step)) await home.PostAsync(who, $"mise/v1/cook-sessions/{id}/timers/{timer!["id"]}:stop");
            await home.PostAsync(who, $"mise/v1/cook-sessions/{id}/steps/{step}:complete");
        }
    }
}
