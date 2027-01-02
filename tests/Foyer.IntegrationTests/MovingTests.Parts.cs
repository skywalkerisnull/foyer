using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace Foyer.Tests;

/// <summary>What each app does at a move: what stays is put away with the old home, and taking it back puts everything where it was.</summary>
public sealed partial class MovingTests
{
    private static readonly string[] AllOfThem = ["mise", "potager", "tablinum"];

    private Task<Arrangement> WithPartsAsync(bool split) => Arrangement.StartAsync(services, split, AllOfThem,
        () => [new Mise.Server.MiseModule(), new Potager.PotagerModule(), new Tablinum.TablinumModule()], null, "--Push:Enabled=false");

    private static async Task<string> AddAsync(HttpClient api, string path, object body, string? of = null)
    {
        var made = await SendAsync(api, HttpMethod.Post, path, body);
        return (of is null ? made : made.GetProperty(of)).GetProperty("id").GetString()!;
    }

    /// <summary>Everything in these, but for when it was last changed.</summary>
    private static async Task<string> AllAsync(Arrangement foyer)
    {
        List<string> all = [];
        foreach (var (table, key) in new[] { ("tablinum.things", "id"), ("tablinum.jobs", "id"), ("tablinum.job_things", "thing_id"), ("tablinum.papers", "id"), ("tablinum.work", "id"), ("tablinum.trades", "id"), ("tablinum.rooms", "id"),
            ("potager.beds", "id"), ("potager.areas", "id"), ("potager.supports", "id"), ("potager.plantings", "id"), ("potager.plants", "id"), ("potager.grounds", "id"), ("potager.chores", "id"), ("potager.chore_records", "id"), ("tablinum.bins", "id"), ("mise.takeaway_places", "id") })
            all.Add($"{table} {await AskAsync(foyer, $"SELECT string_agg((to_jsonb(t) - 'updated_at' - 'revision')::text, ',' ORDER BY {key}) FROM {table} t")}");
        return string.Join('\n', all);
    }

    private static Dictionary<string, string> Ids(JsonElement list, string of) => list.GetProperty(of).EnumerateArray().ToDictionary(t => t.GetProperty("name").GetString()!, t => t.GetProperty("id").GetString()!);

    private static async Task<(string Id, string To)> ComingAsync(HttpClient api)
    {
        var move = (await MovingAsync(api)).GetProperty("move");
        return (move.GetProperty("id").GetString()!, move.GetProperty("to").GetProperty("id").GetString()!);
    }

    /// <summary>Changes over or back, and waits for an app that took too long to answer: it follows by itself (ADR-0027).</summary>
    private static async Task PressAsync(HttpClient api, string what, object of)
    {
        await SendAsync(api, HttpMethod.Post, "/v1/moving:" + what, of);
        for (var i = 0; i < 400 && (await MovingAsync(api)).GetProperty("stillChanging").GetArrayLength() > 0; i++) await Task.Delay(150, Ct);
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task What_stays_is_left_with_the_old_home_and_comes_back(bool split)
    {
        await using var foyer = await WithPartsAsync(split);
        using var alex = await foyer.ApiAsync("parent");
        await HomeAsync(foyer, alex);
        const string House = "/tablinum/v1/", Yard = "/potager/v1/";
        var gutters = await AddAsync(alex, House + "things", new { name = "Gutters", place = "Outside", kind = "THING_KIND_BUILDING" });
        var dishwasher = await AddAsync(alex, House + "things", new { name = "Dishwasher", place = "Kitchen", kind = "THING_KIND_APPLIANCE" });
        var fridge = await AddAsync(alex, House + "things", new { name = "Fridge", place = "kitchen", kind = "THING_KIND_APPLIANCE" });
        object every = new { every = new { count = 3, unit = "UNIT_MONTHS" } };
        var wipe = await AddAsync(alex, House + "jobs", new { thingId = dishwasher, name = "Wipe the seals", schedule = every, nextDue = Day(3), also = new { things = new[] { new { thingId = fridge } } } });
        await AddAsync(alex, House + "jobs", new { thingId = gutters, name = "Clear the gutters", schedule = every, nextDue = Day(4) });
        await AddAsync(alex, House + "jobs", new { name = "Spray for ants", schedule = every, nextDue = Day(5) });
        var paper = await AddAsync(alex, House + $"things/{dishwasher}/papers", new { kind = "PAPER_KIND_MANUAL", name = "Book", content = "%PDF-1.4\n%%EOF"u8.ToArray() });
        var plumber = await AddAsync(alex, House + "trades", new { name = "Pip's Plumbing", does = "Plumber" });
        await AddAsync(alex, House + "work", new { thingId = dishwasher, what = "New hose", tradeId = plumber });
        var noodles = await AddAsync(alex, "/mise/v1/takeaway-places", new { name = "Noodle Hut" });

        var area = await AddAsync(alex, Yard + "areas", new { name = "Garden", widthCm = 900, lengthCm = 600 });
        object At(int x) => new { areaId = area, xCm = x, yCm = 100 };
        var plot = await AddAsync(alex, Yard + "beds", new { name = "Long bed", kind = "BED_KIND_BED", widthCm = 200, lengthCm = 90, placement = At(200) });
        var box = await AddAsync(alex, Yard + "beds", new { name = "Box", kind = "BED_KIND_RAISED", widthCm = 180, lengthCm = 90, reservoirLitres = 60, placement = At(500) });
        var plants = Ids(await SendAsync(alex, HttpMethod.Get, Yard + "plants"), "plants");
        var (ends, goesOn) = (await AddAsync(alex, Yard + "plantings", new { plantId = plants["Carrots"], bedId = plot, startedOn = Day(-20) }), await AddAsync(alex, Yard + "plantings", new { plantId = plants["Basil"], bedId = box, startedOn = Day(-20) }));
        await AddAsync(alex, Yard + "supports", new { kind = "SUPPORT_KIND_FENCE", areaId = area, x1Cm = 0, y1Cm = 10, x2Cm = 400, y2Cm = 10, heightCm = 150, name = "Side fence" });
        await DoAsync(foyer, "UPDATE potager.beds SET water_factor = 1.75 WHERE reservoir_litres IS NOT NULL; UPDATE potager.plants SET sow_from = 2, sow_to = 3, months_for = NULL WHERE name = 'Basil'");

        await SendAsync(alex, HttpMethod.Put, "/v1/moving/plan", Fernmere());
        await UntilAsync(foyer, "SELECT count(*) FROM home.homes WHERE climate_to IS NOT NULL AND look_at IS NULL AND name = 'Fernmere'", "1");
        // Somewhere with other months, whatever the made-up weather comes to.
        await DoAsync(foyer, "UPDATE home.weather_place SET climate = 2; UPDATE home.homes SET climate = 3 WHERE name = 'Fernmere'");
        var (id, to) = await ComingAsync(alex);
        var things = (await SendAsync(alex, HttpMethod.Get, "/v1/moving/things")).GetProperty("things").EnumerateArray().ToDictionary(t => t.GetProperty("name").GetString()!);
        Assert.Equal("MOVING_WAY_STAYS", things["Gutters"].GetProperty("guess").GetString());
        Assert.Equal("MOVING_WAY_STAYS", things["Long bed"].GetProperty("guess").GetString());
        Assert.Equal("MOVING_WAY_UNSPECIFIED", things["Box"].GetProperty("guess").GetString());
        Assert.Equal("1 paper, 1 job", things["Dishwasher"].GetProperty("about").GetString());
        Assert.True(things["Noodle Hut"].GetProperty("kept").GetBoolean());
        await SendAsync(alex, HttpMethod.Post, "/v1/moving/things", new
        {
            said = new object[]
            {
                new { part = "tablinum", id = dishwasher, way = "MOVING_WAY_GONE" }, new { part = "tablinum", id = fridge, way = "MOVING_WAY_COMES" }, new { part = "tablinum", id = plumber, way = "MOVING_WAY_STAYS" },
                new { part = "mise", id = noodles, way = "MOVING_WAY_STAYS" }, new { part = "potager", id = box, way = "MOVING_WAY_COMES" }, new { part = "potager", id = Guid.NewGuid(), way = "MOVING_WAY_GONE" },
            },
        });
        var before = await AllAsync(foyer);
        var look = (await SendAsync(alex, HttpMethod.Get, "/v1/moving/preview")).GetProperty("groups").EnumerateArray().Select(g => g.GetProperty("title").GetString()).ToList();
        Assert.Equal(["Where you are", "Mise", "Potager", "Tablinum"], look.Order(StringComparer.Ordinal).OrderBy(t => t != "Where you are"));
        Assert.Equal(before, await AllAsync(foyer));

        await PressAsync(alex, "switch", new { id, to });
        var after = await MovingAsync(alex);
        Assert.Empty(after.GetProperty("stillChanging").EnumerateArray());
        Assert.Contains("Draw the new garden", after.GetProperty("needs").EnumerateArray().Select(n => n.GetProperty("title").GetString()));
        Assert.Equal(["Fridge"], Ids(await SendAsync(alex, HttpMethod.Get, House + "things"), "things").Keys);
        // The round goes on for what came, and the others stop.
        var jobs = (await SendAsync(alex, HttpMethod.Get, House + "jobs")).GetProperty("jobs").EnumerateArray().ToList();
        Assert.Equal([wipe], jobs.Select(j => j.GetProperty("id").GetString()));
        Assert.Equal(fridge, jobs[0].GetProperty("thingId").GetString());
        Assert.Empty((await SendAsync(alex, HttpMethod.Get, House + "trades")).GetProperty("trades").EnumerateArray());
        Assert.Empty((await SendAsync(alex, HttpMethod.Get, "/mise/v1/takeaway-places")).GetProperty("places").EnumerateArray());
        // Still there to read.
        using (var file = await alex.GetAsync(House + $"papers/{paper}/file", Ct)) Assert.Equal(HttpStatusCode.OK, file.StatusCode);
        var garden = await SendAsync(alex, HttpMethod.Get, Yard + "garden");
        Assert.Empty(garden.GetProperty("areas").EnumerateArray());
        Assert.Equal(["Box"], Ids(garden, "beds").Keys);
        Assert.Equal("1.20", await AskAsync(foyer, "SELECT water_factor::text FROM potager.beds WHERE name = 'Box' AND area_id IS NULL"));
        Assert.Equal("t", await AskAsync(foyer, $"SELECT CASE WHEN (SELECT finished_on IS NOT NULL AND bed_id IS NULL FROM potager.plantings WHERE id = '{ends}') AND (SELECT finished_on IS NULL AND bed_id IS NOT NULL FROM potager.plantings WHERE id = '{goesOn}') THEN 't' ELSE 'f' END"));
        Assert.Equal("2 3", await AskAsync(foyer, "SELECT sow_from || ' ' || sow_to FROM potager.plants WHERE name = 'Basil'"));
        Assert.NotEqual("0", await AskAsync(foyer, "SELECT count(*) FROM potager.plants WHERE months_for = 3"));
        var old = after.GetProperty("homes").EnumerateArray().Single(h => h.GetProperty("until").GetString()!.Length > 0).GetProperty("id").GetString();
        var left = (await SendAsync(alex, HttpMethod.Get, "/v1/moving/homes/" + old)).GetProperty("left").EnumerateArray().ToDictionary(l => l.GetProperty("title").GetString()!, l => l.GetProperty("things").EnumerateArray().Select(t => t.GetProperty("name").GetString()!).ToArray());
        Assert.Equal(["Gutters", "Dishwasher"], left["Things"].OrderDescending());
        Assert.Equal(["Book"], left["Papers"]);
        Assert.Equal(["Long bed"], left["Beds and pots"]);
        Assert.Equal(["Noodle Hut"], left["Takeaway places"]);

        Assert.Equal("1.75", await AskAsync(foyer, "SELECT water_factor::text FROM potager.beds_before_move"));
        // A name the old bed had can be used again, and both are there once it's taken back.
        var again = await AddAsync(alex, Yard + "beds", new { name = "Long bed", kind = "BED_KIND_POT" });
        await SendAsync(alex, HttpMethod.Delete, Yard + "beds/" + again);
        await PressAsync(alex, "takeBack", new { id });
        Assert.Equal(before, await AllAsync(foyer));
        Assert.Empty((await MovingAsync(alex)).GetProperty("stillChanging").EnumerateArray());

        // And once more, as they said: twice is no different from once.
        await PressAsync(alex, "switch", new { id, to });
        Assert.Equal(["Fridge"], Ids(await SendAsync(alex, HttpMethod.Get, House + "things"), "things").Keys);
        await AddAsync(alex, Yard + "beds", new { name = "Long bed", kind = "BED_KIND_POT" });
        await AddAsync(alex, House + "things", new { name = "Gate", place = "Outside", kind = "THING_KIND_BUILDING" });
        await PressAsync(alex, "takeBack", new { id });
        Assert.Equal(["Box", "Long bed", "Long bed (Mallee Hollow)"], Ids(await SendAsync(alex, HttpMethod.Get, Yard + "garden"), "beds").Keys.Order(StringComparer.Ordinal));
        Assert.Equal(["Dishwasher", "Fridge", "Gate", "Gutters"], Ids(await SendAsync(alex, HttpMethod.Get, House + "things"), "things").Keys.Order(StringComparer.Ordinal));
    }

    /// <summary>The plan and the list are the family's and not the house's: a meal cooked ahead, what's ticked, what's at home, what went to Coles and where a list began again are the same the minute after as the minute before.</summary>
    [Fact]
    public async Task The_plan_and_the_shopping_go_on_as_they_were()
    {
        await using var foyer = await WithPartsAsync(split: false);
        using var alex = await foyer.ApiAsync("parent");
        await HomeAsync(foyer, alex);
        const string Kitchen = "/mise/v1/";
        var recipe = await AddAsync(alex, Kitchen + "recipes", new { title = "Noodles", servings = 4, ingredients = new object[] { new { name = "leek", quantity = 2 }, new { name = "noodles", quantity = 400, unit = "g" }, new { name = "chilli", quantity = 1 } } });
        // One to cook the day before, and one that has been, to eat in the new home.
        foreach (var (day, cooked) in new[] { (3, false), (4, true) })
        {
            var meal = await AddAsync(alex, Kitchen + "meal-entries", new { date = Day(day), slot = "MEAL_SLOT_DINNER", recipeId = recipe, servings = 4 });
            await SendAsync(alex, HttpMethod.Post, $"{Kitchen}meal-entries/{meal}:cookAhead", new { date = Day(1), startTime = "16:00" });
            if (cooked) await SendAsync(alex, HttpMethod.Post, $"{Kitchen}meal-entries/{meal}:cook", new { });
        }

        object days = new { fromDate = Day(1), untilDate = Day(7) };
        Task<JsonElement> ListAsync() => SendAsync(alex, HttpMethod.Get, $"{Kitchen}shopping-days?days.fromDate={Day(1)}&days.untilDate={Day(7)}");
        async Task TickAsync(string name)
        {
            var item = (await ListAsync()).GetProperty("items").EnumerateArray().Single(i => Of(i, "name") == name);
            await SendAsync(alex, HttpMethod.Post, Kitchen + "shopping-days:check", new { days, keys = new[] { Of(item, "key") }, @checked = true, seen = new[] { Of(item, "seen") } });
        }

        await TickAsync("leek");
        await SendAsync(alex, HttpMethod.Post, Kitchen + "shopping-starts", new { days, kind = "SHOPPING_START_KIND_FRESH" });
        await TickAsync("noodles");
        await DoAsync(foyer, $"""
            INSERT INTO mise.shopping_home (ingredient, from_date, until_date, answer, at, by) VALUES ('chilli', '{Day(1)}', '{Day(7)}', 1, now(), 'Alex');
            WITH sent AS (INSERT INTO mise.shopping_sends (press, sent_to, again, stockcode, name, quantity, at, by) VALUES (gen_random_uuid(), 1, false, '123', 'Leeks', 2, now(), 'Alex') RETURNING id)
            INSERT INTO mise.shopping_send_shares (send_id, entry_id, ingredient, early, unit, quantity) SELECT sent.id, e.id, 'leek', false, '?', 2 FROM sent, mise.meal_entries e;
            """);
        // One of Mise's own meals, and how it's liked: other vegetables than the usual.
        var roast = (await SendAsync(alex, HttpMethod.Post, Kitchen + "starter-meals:add", new { starterIds = new[] { "roast" } })).GetProperty("savedMeals")[0];
        var side = roast.GetProperty("parts").EnumerateArray().Single(p => Of(p, "kind") == "MEAL_PART_KIND_SIDE").GetProperty("choices").EnumerateArray().Select(c => c.GetProperty("line")).Single(l => Of(l, "name") == "Roast vegetables");
        var vegetables = Of(side.GetProperty("meal"), "recipeId");
        var offered = (await SendAsync(alex, HttpMethod.Get, Kitchen + "recipes/" + vegetables)).GetProperty("ingredients").EnumerateArray().First(l => Of(l, "pickGroup").Length > 0 && !l.GetProperty("pickedByDefault").GetBoolean());
        var favourite = await AddAsync(alex, Kitchen + "saved-pizzas", new { name = "Our way", savedMealId = Of(roast, "id"), toppings = new[] { side }, made = new[] { new { recipeId = vegetables, picks = new { names = new[] { Of(offered, "name") } } } } });
        // A note on a recipe, and what was suggested from it.
        await SendAsync(alex, HttpMethod.Post, $"{Kitchen}recipes/{recipe}/notes", new { text = "More chilli next time" });
        await DoAsync(foyer, $"""
            WITH changes AS (INSERT INTO mise.recipe_changes (id, recipe_id, source, state, sent_to, created_at) VALUES (gen_random_uuid(), '{recipe}', 2, 1, 'a model', now()) RETURNING id)
            INSERT INTO mise.recipe_change_lines (changes_id, number, kind, line, pick_group, before_text, after_text, before_minutes, after_minutes, from_note, made) SELECT id, 1, 1, 3, '', '1 chilli', '2 chilli', 0, 0, 'More chilli next time', false FROM changes;
            """);
        string[] tables = ["pizza_made", "recipe_change_lines", "recipe_changes", "recipe_notes", "shopping_began", "shopping_got", "shopping_home", "shopping_sends", "shopping_send_shares", "shopping_starts"];
        // All the kitchen has, whatever is added to it later, but for what the move itself writes.
        var every = (await AskAsync(foyer, "SELECT string_agg(table_name, ',' ORDER BY table_name) FROM information_schema.tables WHERE table_schema = 'mise' AND table_name NOT IN ('__EFMigrationsHistory', 'moved', 'moving_answers', 'notifications_sent', 'plan_news', 'reminder_trial')")).Split(',');
        Assert.Contains("meal_entries", every);
        // The calendar goes on without a part that takes longer than a page waits, and says so: then it's asked again.
        async Task<JsonElement> CalendarAsync()
        {
            for (var waited = System.Diagnostics.Stopwatch.StartNew(); ; await Task.Delay(100, Ct))
            {
                var calendar = await SendAsync(alex, HttpMethod.Get, $"/v1/calendar?first_day={Day(1)}&last_day={Day(7)}");
                if (calendar.GetProperty("unavailableParts").EnumerateArray().All(p => p.GetString() != "mise")) return calendar;
                Assert.True(waited.Elapsed < TimeSpan.FromSeconds(30), "Mise still doesn't answer for the calendar.");
            }
        }

        async Task<string> KeptAsync()
        {
            List<string> all = [(await ListAsync()).GetRawText(), (await CalendarAsync()).GetProperty("entries").EnumerateArray().Where(e => Of(e, "part") == "mise").Aggregate("", (a, e) => a + e.GetRawText())];
            var ours = (await SendAsync(alex, HttpMethod.Get, Kitchen + "saved-meals")).GetProperty("savedMeals").EnumerateArray().SelectMany(m => m.GetProperty("kinds").EnumerateArray()).Single(k => Of(k, "id") == favourite);
            Assert.Equal(Of(offered, "name"), Assert.Single(ours.GetProperty("made").EnumerateArray()).GetProperty("picks").GetProperty("names").EnumerateArray().Single().GetString());
            foreach (var table in every) all.Add(await AskAsync(foyer, $"SELECT count(*) || ' ' || coalesce(string_agg(t::text, ',' ORDER BY t::text), '') FROM mise.{table} t"));
            return string.Join('\n', all);
        }

        var before = await KeptAsync();
        foreach (var table in tables) Assert.NotEqual("0", await AskAsync(foyer, $"SELECT count(*) FROM mise.{table}"));
        await SendAsync(alex, HttpMethod.Put, "/v1/moving/plan", Fernmere());
        var (id, to) = await ComingAsync(alex);
        await PressAsync(alex, "switch", new { id, to });
        Assert.Equal(before, await KeptAsync());
        await PressAsync(alex, "takeBack", new { id });
        Assert.Equal(before, await KeptAsync());
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task The_bins_the_lawn_and_their_chores_stop_and_go_on_again(bool split)
    {
        await using var foyer = await WithPartsAsync(split);
        using var alex = await foyer.ApiAsync("parent");
        await HomeAsync(foyer, alex);
        const string House = "/tablinum/v1/", Yard = "/potager/v1/";
        string days = $"{House}bin-days?firstDay={Day(1)}&lastDay={Day(21)}";
        async Task<string[]> BinsAsync() => [.. (await SendAsync(alex, HttpMethod.Get, days)).GetProperty("days").EnumerateArray().Select(d => $"{Of(d, "day")} {Of(d, "names")}")];
        async Task<string[]> ChoresAsync() => [.. (await SendAsync(alex, HttpMethod.Get, Yard + "chores")).GetProperty("chores").EnumerateArray().Select(c => Of(c.TryGetProperty("chore", out var its) ? its : c, "id")).Order(StringComparer.Ordinal)];
        var red = await AddAsync(alex, House + "bins", new { name = "Red", lid = "#d5224f", count = 1, holds = "Rubbish", schedule = new { every = new { weeks = 1 } } });
        var lawn = await AddAsync(alex, Yard + "grounds", new { kind = "GROUND_KIND_LAWN", name = "Back lawn" });
        var box = await AddAsync(alex, Yard + "beds", new { name = "Box", kind = "BED_KIND_RAISED", widthCm = 180, lengthCm = 90 });
        object weekly = new { repeat = new { every = new { count = 7, unit = "EVERY_UNIT_DAYS" } } };
        var mow = await AddAsync(alex, Yard + "chores", new { kind = "CHORE_KIND_MOW", about = new { groundId = lawn }, when = weekly });
        var tidy = await AddAsync(alex, Yard + "chores", new { kind = "CHORE_KIND_OWN", name = "Tidy the shed", when = weekly });
        var weed = await AddAsync(alex, Yard + "chores", new { kind = "CHORE_KIND_WEED", about = new { bedId = box }, when = weekly });
        foreach (var chore in new[] { mow, weed }) await SendAsync(alex, HttpMethod.Post, $"{Yard}chores/{chore}:finish", new { doneOn = Day(-1) });
        var (was, chores) = (await BinsAsync(), await ChoresAsync());
        Assert.Equal(3, was.Length);
        Assert.Equal(new[] { mow, tidy, weed }.Order(StringComparer.Ordinal), chores);

        await SendAsync(alex, HttpMethod.Put, "/v1/moving/plan", Fernmere());
        var (id, to) = await ComingAsync(alex);
        await SendAsync(alex, HttpMethod.Post, "/v1/moving/things", new { said = new object[] { new { part = "potager", id = box, way = "MOVING_WAY_COMES" } } });
        var before = await AllAsync(foyer);
        var look = (await SendAsync(alex, HttpMethod.Get, "/v1/moving/preview")).GetProperty("groups").EnumerateArray().SelectMany(g => g.GetProperty("changes").EnumerateArray()).Select(c => $"{Of(c, "what")}: {Of(c, "after")}").ToList();
        foreach (var said in new[] { "1 bin: Stops", "1 lawn or hedge: Kept under Mallee Hollow", "2 garden chores: Stop", "1 chore on beds that come: Carry on" }) Assert.Contains(said, look);

        await PressAsync(alex, "switch", new { id, to });
        Assert.Empty(await BinsAsync());
        Assert.Equal([weed], await ChoresAsync());
        Assert.Empty((await SendAsync(alex, HttpMethod.Get, Yard + "grounds")).GetProperty("grounds").EnumerateArray());
        var after = await MovingAsync(alex);
        bool Done() => after.GetProperty("needs").EnumerateArray().Single(n => Of(n, "path") == "/tablinum/bins/setup").GetProperty("done").GetBoolean();
        Assert.False(Done());
        var old = Of(after.GetProperty("homes").EnumerateArray().Single(h => Of(h, "until").Length > 0), "id");
        var left = (await SendAsync(alex, HttpMethod.Get, "/v1/moving/homes/" + old)).GetProperty("left").EnumerateArray().ToDictionary(l => Of(l, "title"), l => l.GetProperty("things").EnumerateArray().Select(t => Of(t, "name")).ToArray());
        Assert.Equal((["Red"], ["Back lawn"], ["Mow Back lawn"]), (left["Bins"], left["Lawns and hedges"], left["Chores done there"]), (a, b) => a.Item1.SequenceEqual(b.Item1) && a.Item2.SequenceEqual(b.Item2) && a.Item3.SequenceEqual(b.Item3));
        await PressAsync(alex, "takeBack", new { id });
        Assert.Equal(before, await AllAsync(foyer));

        // The next council has another day, and a lawn there has the same name. Taken back, the old bins go on their own day.
        await PressAsync(alex, "switch", new { id, to });
        await SendAsync(alex, HttpMethod.Put, "/v1/settings/tablinum.bins_day", new { value = "Thursday" });
        // The house is told within a moment, but on a busy machine that has no set length: until then the old bins would go by the new day.
        var its = foyer.Of("tablinum").Services.GetRequiredService<ISettings>();
        for (var i = 0; i < 300 && its.Get(Tablinum.Bins.BinSettings.Day) != DayOfWeek.Thursday; i++) await Task.Delay(100, Ct);
        Assert.Equal(DayOfWeek.Thursday, its.Get(Tablinum.Bins.BinSettings.Day));
        await AddAsync(alex, House + "bins", new { name = "Blue", lid = "#2255aa", count = 1, schedule = new { every = new { weeks = 1, day = "BIN_WEEKDAY_THURSDAY" } } });
        await AddAsync(alex, Yard + "grounds", new { kind = "GROUND_KIND_LAWN", name = "Back lawn" });
        after = await MovingAsync(alex);
        Assert.True(Done());
        await PressAsync(alex, "takeBack", new { id });
        Assert.Equal(was, (await BinsAsync()).Where(d => d.EndsWith("Red", StringComparison.Ordinal)));
        Assert.Equal(["Back lawn", "Back lawn (Mallee Hollow)"], Ids(await SendAsync(alex, HttpMethod.Get, Yard + "grounds"), "grounds").Keys.Order(StringComparer.Ordinal));
        Assert.Equal(chores, await ChoresAsync());
    }

    /// <summary>Takes the move back while it's changing over, as somebody might.</summary>
    private sealed class Interrupted(Func<Task> meanwhile) : IMovesHome
    {
        public bool Moved { get; private set; }
        public string Module => "made-up";
        public Task<MovingLook> LookAsync(HomeMove move, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> HasMovedAsync(HomeMove move, CancellationToken ct) => Task.FromResult(Moved);

        public async Task SwitchAsync(HomeMove move, CancellationToken ct)
        {
            await meanwhile();
            Moved = true;
        }

        public Task TakeBackAsync(HomeMove move, CancellationToken ct)
        {
            Moved = false;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task One_taken_back_while_an_app_was_changing_over_is_put_back_there_too()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var alex = await foyer.ApiAsync("parent");
        await HomeAsync(foyer, alex);
        await SendAsync(alex, HttpMethod.Put, "/v1/moving/plan", Fernmere());
        var (id, to) = await ComingAsync(alex);
        await SendAsync(alex, HttpMethod.Post, "/v1/moving:switch", new { id, to });
        await using var scope = foyer.Front.Services.CreateAsyncScope();
        var app = new Interrupted(() => SendAsync(alex, HttpMethod.Post, "/v1/moving:takeBack", new { id }));
        await new Foyer.Host.Moving.MovedParts(scope.ServiceProvider.GetRequiredService<Foyer.Host.Moving.HomeMover>(), [app]).SettleAsync(app, Ct);
        Assert.False(app.Moved);
    }

    [Fact]
    public async Task One_that_was_not_running_changes_over_by_itself()
    {
        await using var foyer = await WithPartsAsync(split: true);
        using var alex = await foyer.ApiAsync("parent");
        await HomeAsync(foyer, alex);
        await AddAsync(alex, "/tablinum/v1/things", new { name = "Gutters", kind = "THING_KIND_BUILDING" });
        await SendAsync(alex, HttpMethod.Put, "/v1/moving/plan", Fernmere());
        var (id, to) = await ComingAsync(alex);
        await foyer.StopOneAsync("tablinum");
        await SendAsync(alex, HttpMethod.Post, "/v1/moving:switch", new { id, to });
        Assert.Equal("", await AskAsync(foyer, "SELECT left_with FROM tablinum.things"));
        await foyer.StartOneAsync("tablinum");
        for (var i = 0; i < 400 && await AskAsync(foyer, "SELECT left_with FROM tablinum.things") != id; i++) await Task.Delay(100, Ct);
        Assert.Equal(id, await AskAsync(foyer, "SELECT left_with FROM tablinum.things"));
        // Only an adult is told any of it, whoever asks the part itself.
        using var child = await foyer.ApiAsync("child");
        using var refused = await child.GetAsync("/tablinum/_parts/moving/after", Ct);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
    }
}
