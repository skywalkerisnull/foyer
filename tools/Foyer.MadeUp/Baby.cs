namespace Foyer.MadeUp;

/// <summary>Two weeks in the life of Pip, seven months old: feeds, sleep, nappies, first foods, and how much she's grown.</summary>
internal static class Baby
{
    private const int Age = 224;

    public static async Task FillAsync(Household home, When when)
    {
        const string Api = "feeding/v1/";
        var babies = (await home.GetAsync("Alex", Api + "babies"))["babies"]?.AsArray();
        var pip = new { name = "Pip", birthDate = when.Day(-Age), sex = "BABY_SEX_FEMALE", birthWeightKg = 3.4, birthLengthCm = 49.5 };
        var baby = babies is { Count: > 0 } ? (int)babies[0]!["id"]! : (int)(await home.PostAsync("Alex", Api + "babies", pip))["id"]!;
        if (babies is { Count: > 0 }) await home.PutAsync("Alex", $"{Api}baby?babyId={baby}", pip);

        var chance = new Random(20261022);
        int About(int middle, int give) => middle + chance.Next(-give, give + 1);

        // Things happen at about the same time each day, and never on the dot. Nothing that hasn't happened yet is written down.
        async Task AddAsync(int day, string time, string to, Func<string, object> what, int give = 9)
        {
            var at = when.At(day, time).AddMinutes(give == 0 ? 0 : About(0, give));
            if (at < when.Now) await home.PostAsync(at.Hour is >= 19 or < 5 ? "Sam" : "Alex", $"{Api}{to}?babyId={baby}", what(When.Moment(at)));
        }

        async Task SleepAsync(int day, string from, int minutes, int give)
        {
            var (start, lasts) = (when.At(day, from).AddMinutes(About(0, 8)), minutes + About(0, give));
            if (start.AddMinutes(lasts) < when.Now) await home.PostAsync("Sam", $"{Api}sleeps?babyId={baby}", new { startTime = When.Moment(start), endTime = When.Moment(start.AddMinutes(lasts)) });
        }

        for (var day = -20; day <= 0; day++)
        {
            await AddAsync(day, "03:15", "feeds", t => new { time = t, breast = true, breastMinutes = About(9, 2), attachment = "A" });
            await AddAsync(day, "06:20", "feeds", t => new { time = t, breast = true, breastMinutes = About(14, 3), attachment = "A", vitaminD = day != -8 });
            await AddAsync(day, "10:20", "feeds", t => new { time = t, formula = true, formulaMl = 10 * About(16, 2) });
            await AddAsync(day, "14:05", "feeds", t => new { time = t, breast = true, breastMinutes = About(11, 3), attachment = "B" });
            await AddAsync(day, "16:40", "feeds", t => new { time = t, ebm = true, ebmMl = 10 * About(13, 2) });
            await AddAsync(day, "18:55", "feeds", t => new { time = t, breast = true, breastMinutes = About(16, 3), attachment = "A" });

            foreach (var (at, wet, dirty) in new (string, string, string?)[] { ("06:45", "LARGE", null), ("09:10", "SMALL", "MEDIUM"), ("12:50", "MEDIUM", null), ("15:50", "MEDIUM", day % 3 == 0 ? "SMALL" : null), ("18:30", "SMALL", null) })
            {
                await AddAsync(day, at, "nappies", t => dirty is null ? new { time = t, wet = "NAPPY_SIZE_" + wet } : new { time = t, wet = "NAPPY_SIZE_" + wet, dirty = "NAPPY_SIZE_" + dirty, bowels = "BOWELS_WET", colour = "NAPPY_COLOUR_BROWN" });
            }

            await SleepAsync(day - 1, "19:25", 455, 12);
            await SleepAsync(day, "03:40", 145, 10);
            await SleepAsync(day, "08:15", 60, 15);
            await SleepAsync(day, "11:20", 85, 18);
            await SleepAsync(day, "14:50", 38, 9);
        }

        // From birth on, by the month: kilograms, length and head.
        (double Kg, double Cm, double Head)[] grown = [(3.4, 49.5, 34.0), (4.3, 53.6, 36.5), (5.2, 57.2, 38.3), (5.9, 59.9, 39.6), (6.5, 62.3, 40.6), (7.0, 64.3, 41.5), (7.4, 65.9, 42.2), (7.8, 67.6, 42.9)];
        foreach (var (g, month) in grown.Select((g, m) => (g, m)))
        {
            await home.PostAsync("Alex", $"{Api}measurements?babyId={baby}", new
            {
                time = When.Moment(when.At(-Age + Math.Min(month * 31, Age - 3), "10:00")), weightKg = g.Kg, lengthCm = g.Cm, headCm = g.Head, scale = "SCALE_KIND_DIGITAL_BABY", lengthMethod = "LENGTH_METHOD_MAT", lengthPosture = "LENGTH_POSTURE_LYING",
            });
        }

        foreach (var (day, title, notes, kind) in new (int, string, string, string)[]
        {
            (-150, "First real smile", "At the kettle", "MILESTONE"), (-92, "Rolled over", "Both ways by the afternoon", "MILESTONE"), (-40, "Six-month check", "All well", "MEDICAL"), (-19, "Sat up by herself", "For a whole minute", "MILESTONE"), (-4, "First tooth", "Bottom left", "MILESTONE"),
        })
        {
            await home.PostAsync("Alex", $"{Api}events?babyId={baby}", new { time = When.Moment(when.At(day, "11:30")), category = "EVENT_CATEGORY_" + kind, title, notes });
        }

        // Foyer starts with no foods, so these are added as a parent would: how often, for those best kept up.
        var foods = new Dictionary<string, int>();
        foreach (var food in "Apple, Avocado, Banana, Blueberry, Broccoli, Carrot, Peas, Pear, Potato, Pumpkin, Spinach, Strawberry, Sweet Potato, Tomato, Zucchini, Rice, Oats, Lentils, Chickpeas, Beef, Chicken, Tofu, Egg*, Peanuts*, Wheat*, Cow's Milk*, Cheese*, Fish*, Sesame*".Split(", "))
        {
            var (name, allergen) = (food.TrimEnd('*'), food.EndsWith('*'));
            foods[name] = (int)(await home.PostAsync("Alex", Api + "foods", new { name, tier = "FOOD_TIER_INGREDIENT", allergen, everyDays = allergen ? 7 : (int?)null }))["id"]!;
        }

        int[] Ids(string names) => [.. names.Split(", ").Select(n => foods[n])];
        async Task ServeAsync(int day, string time, string meal, string what, string notes = "")
        {
            if (when.HasBeen(day, time)) await home.PostAsync("Alex", $"{Api}servings", new { time = when.Said(day, time), timeZone = "Australia/Brisbane", mealOfDay = "MEAL_OF_DAY_" + meal, foodIds = Ids(what), notes, babyId = baby });
        }

        // Something new every few days from six months, and each allergen again often enough.
        (int Day, string Lunch)[] first = [(-41, "Pumpkin"), (-39, "Sweet Potato"), (-37, "Pear"), (-35, "Egg, Sweet Potato"), (-33, "Avocado"), (-31, "Oats, Pear"), (-29, "Peanuts, Banana"), (-27, "Chicken, Carrot"), (-25, "Egg, Avocado"), (-23, "Cow's Milk, Oats"), (-21, "Lentils, Pumpkin"),
            (-19, "Peanuts, Apple"), (-17, "Wheat, Avocado"), (-15, "Fish, Potato"), (-13, "Egg, Spinach"), (-11, "Sesame, Chickpeas"), (-9, "Cheese, Broccoli"), (-7, "Peanuts, Banana"), (-6, "Beef, Pumpkin"), (-5, "Egg, Tomato"), (-4, "Wheat, Avocado"), (-3, "Fish, Peas"), (-2, "Tofu, Rice, Broccoli"), (-1, "Chicken, Sweet Potato, Zucchini")];
        foreach (var (day, lunch) in first) await ServeAsync(day, "12:20", "LUNCH", lunch);
        for (var day = -20; day <= 0; day++) await ServeAsync(day, "07:30", "BREAKFAST", day % 3 == 0 ? "Oats, Pear" : day % 3 == -1 ? "Oats, Banana" : "Cow's Milk, Oats, Blueberry");
        await ServeAsync(0, "13:10", "LUNCH", "Peanuts, Strawberry, Oats", "Most of it on the floor");
        await ServeAsync(0, "17:15", "DINNER", "Beef, Carrot, Potato", "Wanted more");

        // The strawberries, perhaps.
        if (when.HasBeen(0, "13:40"))
        {
            await home.PostAsync("Alex", $"{Api}reactions?babyId={baby}&timeZone=Australia/Brisbane", new { time = when.Said(0, "13:40"), severity = "REACTION_SEVERITY_MILD", description = "Pink round the mouth, gone in twenty minutes", foodIds = Ids("Strawberry") });
        }

        (string Breakfast, string Lunch, string Dinner)[] next = [("Egg, Avocado", "Fish, Peas", "Chicken, Sweet Potato"), ("Oats, Pear", "Lentils, Carrot", "Pumpkin, Wheat"), ("Egg, Avocado", "Peanuts, Banana", "Beef, Broccoli"), ("Oats, Pear", "Tofu, Rice", "Cheese, Zucchini")];
        for (var day = 1; day <= next.Length; day++)
        {
            foreach (var (meal, what) in new[] { ("BREAKFAST", next[day - 1].Breakfast), ("LUNCH", next[day - 1].Lunch), ("DINNER", next[day - 1].Dinner) })
            {
                await home.PutAsync("Alex", $"{Api}plans?babyId={baby}", new { date = when.Day(day), mealOfDay = "MEAL_OF_DAY_" + meal, items = Ids(what).Select(id => new { foodId = id }) });
            }
        }
    }
}
