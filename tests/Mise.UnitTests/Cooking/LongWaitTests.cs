using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Cooking;

namespace Mise.UnitTests.Cooking;

/// <summary>Recipes that go over days (ADR-0011): split at their long waits, each hands-on part on its own day.</summary>
public class LongWaitTests
{
    private static readonly TimeZoneInfo Brisbane = TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane");
    private static readonly TimeZoneInfo Melbourne = TimeZoneInfo.FindSystemTimeZoneById("Australia/Melbourne");
    // Saturday 19 December 2026.
    private static readonly DateOnly Saturday = new(2026, 12, 19);

    private static DateTimeOffset At(DateOnly day, int hour, int minute = 0, TimeZoneInfo? zone = null) => Mise.Server.Plans.ServeTimes.At(day, new TimeOnly(hour, minute), zone ?? Brisbane);
    private static DateTimeOffset At(int day, int hour, int minute = 0) => At(new DateOnly(2026, 12, day), hour, minute);

    private static RecipeStep Step(string text, int minutes = 0, int celsius = 0) => new()
    {
        Text = text, Timing = new StepTiming { Kind = minutes > 0 ? StepTimingKind.Fixed : StepTimingKind.None, Minutes = minutes },
        Appliance = celsius > 0 ? Appliance.Oven : Appliance.Unspecified, Celsius = celsius,
    };

    private static RecipeStep Wait(string text, int minutes, int shortest = 0, int longest = 0, string name = "") => new()
    {
        Text = text, Timing = new StepTiming { Kind = StepTimingKind.LongWait, WaitMinutes = minutes, ShortestMinutes = shortest, LongestMinutes = longest, PartName = name, WaitPlace = WaitPlace.Fridge },
    };

    private static Recipe Of(string title, params RecipeStep[] steps)
    {
        var r = new Recipe { Id = title, Title = title, Servings = 4 };
        r.Method.AddRange(steps);
        return r;
    }

    private const int Day = 1440;

    // Hands-on 95 min, the fridge for 2 to 3 days (3 is best), then 2 h out, 20 to shape, 10 to bake: 150 min.
    private static Recipe Pizza() => Of("Pizza",
        Step("Mix the flour, water and yeast.", 5), Step("Rest.", 20), Step("Knead.", 10), Step("Rest again.", 60), Step("Divide into balls."),
        Wait("Into the fridge.", 3 * Day, 2 * Day, 3 * Day, "Make the dough"),
        Step("Take the balls out.", 120), Step("Shape them.", 20), Step("Bake.", 10, 250));

    [Fact]
    public void Amounts_in_the_words_of_any_part_are_said_for_the_servings()
    {
        var recipe = Pizza();
        recipe.Ingredients.Add(new Ingredient { Name = "flour", Quantity = 500, Unit = "g" });
        recipe.Method[0].Text = "Mix the {flour} and water.";
        recipe.Method[7].Text = "Shape them on the {flour}.";
        var plan = CookPlanner.Plan(Input(recipe, At(19, 18, 30), At(14, 9)) with { Servings = 8 });
        Assert.Equal(["Mix the 1 kg flour and water.", "Shape them on the 1 kg flour."], [plan.Steps[0].Text, plan.Steps[7].Text]);
        Assert.Equal([0], plan.Steps[0].IngredientIndexes);
    }

    private static CookPlanInput Input(Recipe recipe, DateTimeOffset? serve, DateTimeOffset now, DateTimeOffset? start = null, TimeZoneInfo? zone = null, int from = 1, params PartKnown[] known) =>
        new(recipe, null, 4, 0, Doneness.Unspecified, serve, start, now) { Days = new OverDays { Zone = zone ?? Brisbane, EarlyAt = new(18, 0), EatAt = new(18, 30), From = from, Known = known } };

    private static DateTimeOffset Starts(CookPlan plan, int part) => plan.Parts[part - 1].StartTime.ToDateTimeOffset();

    [Fact]
    public void The_dough_is_made_on_wednesday_evening_for_saturdays_pizza()
    {
        var plan = CookPlanner.Plan(Input(Pizza(), At(19, 18, 30), At(14, 9)));

        Assert.Equal(["Make the dough", ""], plan.Parts.Select(p => p.Name));
        Assert.Equal(At(16, 18), Starts(plan, 1));
        Assert.Equal(At(19, 16), Starts(plan, 2));
        Assert.Equal(At(16, 18), plan.StartTime.ToDateTimeOffset());
        Assert.Null(plan.ReadyTime);
        // The steps are on their own days, and the wait has no timer.
        Assert.Equal([1, 1, 1, 1, 1, 1, 2, 2, 2], plan.Steps.Select(s => s.Part));
        Assert.Equal(At(16, 18, 5), plan.Steps[1].StartTime.ToDateTimeOffset());
        var wait = plan.Steps[5];
        Assert.Equal((0, At(16, 19, 35), At(19, 16)), (wait.Minutes, wait.StartTime.ToDateTimeOffset(), wait.WaitEndTime.ToDateTimeOffset()));
        Assert.Equal(At(19, 18, 20), plan.Steps[8].StartTime.ToDateTimeOffset());
    }

    [Fact]
    public void A_recipe_without_a_long_wait_has_no_parts()
    {
        var plan = CookPlanner.Plan(Input(Of("Soup", Step("Simmer.", 45)), At(19, 18, 30), At(14, 9)));
        Assert.Empty(plan.Parts);
        Assert.All(plan.Steps, s => Assert.Equal(0, s.Part));
        Assert.Equal(At(19, 17, 45), plan.StartTime.ToDateTimeOffset());
    }

    [Fact]
    public void A_wait_with_no_give_is_kept_exactly()
    {
        var plan = CookPlanner.Plan(Input(Of("Brine", Step("Make the brine.", 30), Wait("Brine it.", 2 * Day), Step("Roast it.", 90)), At(19, 18, 30), At(14, 9)));
        Assert.Equal(At(17, 16, 30), Starts(plan, 1));
    }

    [Fact]
    public void Nothing_is_put_in_the_middle_of_the_night_when_the_wait_can_help_it()
    {
        // Overnight, 8 to 12 hours: 6 pm the evening before is too long, so it's 7 am, not 3.
        var plan = CookPlanner.Plan(Input(Of("Ribs", Wait("Marinate.", 10 * 60, 8 * 60, 12 * 60), Step("Bake.", 180)), At(19, 18), At(14, 9)));
        Assert.Equal(At(19, 7), Starts(plan, 1));
        // 12 to 24 hours has an evening in it.
        plan = CookPlanner.Plan(Input(Of("Ribs", Wait("Marinate.", Day, 12 * 60, Day), Step("Bake.", 180)), At(19, 18), At(14, 9)));
        Assert.Equal(At(18, 18), Starts(plan, 1));
    }

    [Fact]
    public void Several_waits_are_each_their_own_day()
    {
        var bread = Of("Sourdough", Step("Feed the starter.", 10), Wait("Leave it.", Day, 18 * 60, 30 * 60, "Feed the starter"), Step("Mix and fold.", 240),
            Wait("Prove in the fridge.", Day, 12 * 60, 2 * Day, "Make the dough"), Step("Bake.", 45, 230));
        var plan = CookPlanner.Plan(Input(bread, At(19, 9), At(14, 9)));
        Assert.Equal(3, plan.Parts.Count);
        Assert.Equal(At(17, 18), Starts(plan, 2));
        Assert.Equal(At(16, 18), Starts(plan, 1));
        // On for the last part only, and off again after it.
        Assert.Equal([230, 0], plan.Heat.Select(h => h.Celsius));
    }

    [Fact]
    public void Too_late_says_the_soonest_it_could_be_ready_at_the_same_time_of_day()
    {
        // Friday morning for Saturday: two days in the fridge from now is Sunday, but 2 h 30 later than the pizza's own time.
        var plan = CookPlanner.Plan(Input(Pizza(), At(19, 18, 30), At(18, 9)));
        Assert.Equal(At(20, 18, 30), plan.ReadyTime.ToDateTimeOffset());
        plan = CookPlanner.Plan(Input(Pizza(), At(19, 18, 30), At(18, 20)));
        Assert.Equal(At(21, 18, 30), plan.ReadyTime.ToDateTimeOffset());
        // Thursday at 2:25 is just in time; five to three isn't.
        Assert.Null(CookPlanner.Plan(Input(Pizza(), At(19, 18, 30), At(17, 14, 25))).ReadyTime);
        Assert.NotNull(CookPlanner.Plan(Input(Pizza(), At(19, 18, 30), At(17, 14, 55))).ReadyTime);
    }

    [Fact]
    public void A_missed_day_goes_on_to_the_next_that_still_works()
    {
        var plan = CookPlanner.Plan(Input(Pizza(), At(19, 18, 30), At(17, 9)));
        Assert.Null(plan.ReadyTime);
        // Thursday 6 pm would be too short a wait: as late as it can be is 2:25.
        Assert.Equal(At(17, 14, 25), Starts(plan, 1));
    }

    [Fact]
    public void A_part_moved_by_hand_keeps_to_what_the_waits_allow_and_the_others_follow()
    {
        var plan = CookPlanner.Plan(Input(Pizza(), At(19, 18, 30), At(14, 9), known: new PartKnown(1, MovedTo: At(17, 10))));
        Assert.Equal(At(17, 10), Starts(plan, 1));
        // Out of range: as near as it goes.
        plan = CookPlanner.Plan(Input(Pizza(), At(19, 18, 30), At(14, 9), known: new PartKnown(1, MovedTo: At(18, 10))));
        Assert.Equal(At(17, 14, 25), Starts(plan, 1));

        // The second of three parts moved: the first goes with it.
        var bread = Of("Bread", Step("Feed.", 10), Wait("Leave.", Day, 18 * 60, 30 * 60), Step("Mix.", 60), Wait("Prove.", 2 * Day, Day, 4 * Day), Step("Bake.", 60));
        Assert.Equal(At(16, 18), Starts(CookPlanner.Plan(Input(bread, At(19, 18), At(10, 9))), 1));
        plan = CookPlanner.Plan(Input(bread, At(19, 18), At(10, 9), known: new PartKnown(2, MovedTo: At(16, 18))));
        Assert.Equal((At(15, 18), At(16, 18)), (Starts(plan, 1), Starts(plan, 2)));
    }

    [Fact]
    public void What_follows_is_worked_out_from_when_a_part_was_really_done()
    {
        var bread = Of("Bread", Step("Feed.", 10), Wait("Leave.", Day, 18 * 60, 30 * 60), Step("Mix.", 60), Wait("Prove.", 2 * Day, Day, 4 * Day), Step("Bake.", 60));
        // Fed at 8 in the morning, not 6 in the evening: 18 to 30 hours on is before 2 pm the next day.
        var plan = CookPlanner.Plan(Input(bread, At(19, 18), At(15, 9), known: new PartKnown(1, At(15, 8))));
        Assert.Equal(At(15, 8), plan.Parts[0].DoneTime.ToDateTimeOffset());
        Assert.InRange(Starts(plan, 2), At(16, 2), At(16, 14));
        Assert.Equal(At(16, 8), Starts(plan, 2));
        Assert.Equal(At(16, 8), plan.StartTime.ToDateTimeOffset());

        // The dough was made on Friday after all: it needs its two days.
        plan = CookPlanner.Plan(Input(Pizza(), At(19, 18, 30), At(18, 20), known: new PartKnown(1, At(18, 19))));
        Assert.Equal(At(21, 18, 30), plan.ReadyTime.ToDateTimeOffset());
    }

    [Theory]
    [InlineData(2026, 10, 4)] // forward an hour in the small hours of that Sunday
    [InlineData(2027, 4, 4)] // back an hour
    public void The_clocks_changing_in_a_wait_doesnt_shift_the_time_of_day(int year, int month, int day)
    {
        var sunday = new DateOnly(year, month, day);
        var marinade = Of("Ham", Step("Rub it.", 30), Wait("Cure it.", 3 * Day, 2 * Day, 4 * Day), Step("Bake.", 60));
        var plan = CookPlanner.Plan(Input(marinade, At(sunday.AddDays(1), 18, 30, Melbourne), At(sunday.AddDays(-9), 9, 0, Melbourne), zone: Melbourne));
        Assert.Equal(At(sunday.AddDays(-2), 18, 0, Melbourne), Starts(plan, 1));

        var exact = Of("Ham", Step("Rub it.", 30), Wait("Cure it.", 3 * Day), Step("Bake.", 60));
        plan = CookPlanner.Plan(Input(exact, At(sunday.AddDays(1), 18, 30, Melbourne), At(sunday.AddDays(-9), 9, 0, Melbourne), zone: Melbourne));
        Assert.Equal(At(sunday.AddDays(-2), 17, 0, Melbourne), Starts(plan, 1));
    }

    [Fact]
    public void Starting_now_with_nothing_said_about_eating_chooses_a_day()
    {
        var plan = CookPlanner.Plan(Input(Pizza(), null, At(15, 17), start: At(15, 17)));
        Assert.Equal(At(15, 17), Starts(plan, 1));
        // Three days on, less the time for dinner: Friday at 6:30 is within the 2 to 3 days.
        Assert.Equal(At(18, 18, 30), plan.ServeTime.ToDateTimeOffset());
        Assert.Null(plan.ReadyTime);
    }

    [Fact]
    public void An_early_part_can_be_started_at_another_time_than_planned_with_the_meal_where_it_is()
    {
        var plan = CookPlanner.Plan(Input(Pizza(), At(19, 18, 30), At(16, 20), start: At(16, 20)));
        Assert.Equal((At(16, 20), At(19, 16)), (Starts(plan, 1), Starts(plan, 2)));
        Assert.Equal(At(16, 20, 5), plan.Steps[1].StartTime.ToDateTimeOffset());
    }

    [Fact]
    public void The_last_part_can_be_started_with_nothing_known_of_the_first()
    {
        var plan = CookPlanner.Plan(Input(Pizza(), At(19, 18, 30), At(19, 15), from: 2));
        Assert.Null(plan.ReadyTime);
        Assert.Equal(At(19, 16), plan.StartTime.ToDateTimeOffset());
        // Now, eaten when it's ready.
        plan = CookPlanner.Plan(Input(Pizza(), null, At(19, 15), start: At(19, 15), from: 2));
        Assert.Equal((At(19, 15), At(19, 17, 30)), (plan.StartTime.ToDateTimeOffset(), plan.ServeTime.ToDateTimeOffset()));
    }

    [Fact]
    public void A_recipe_can_start_or_end_with_its_wait()
    {
        var plan = CookPlanner.Plan(Input(Of("Gravlax", Step("Cure it.", 20), Wait("Leave it.", 2 * Day, 2 * Day, 3 * Day)), At(19, 12), At(14, 9)));
        Assert.Single(plan.Parts);
        Assert.Equal(At(16, 18), Starts(plan, 1));
        Assert.Equal(At(19, 12), plan.Steps[1].WaitEndTime.ToDateTimeOffset());
    }

    [Fact]
    public void Prep_belongs_to_the_first_part_and_cooking_to_the_last_and_days_of_either_are_the_wait()
    {
        var recipe = Of("Brisket", Step("Rub."), Wait("Overnight.", Day), Step("Smoke."));
        (recipe.PrepMinutes, recipe.CookMinutes) = (30, 300);
        var plan = CookPlanner.Plan(Input(recipe, At(19, 18), At(14, 9)));
        Assert.Equal((At(18, 12, 30), At(19, 13)), (Starts(plan, 1), Starts(plan, 2)));
        (recipe.PrepMinutes, recipe.CookMinutes) = (1470, 0);
        Assert.Equal(At(18, 18), Starts(CookPlanner.Plan(Input(recipe, At(19, 18), At(14, 9))), 1));
    }

    [Fact]
    public void A_roast_brined_first_is_roasted_in_its_last_part()
    {
        var profile = new RoastProfile
        {
            Id = "t", Name = "Turkey", OvenC = 170, RestMinutes = 30, Timings = { new RoastTiming { Doneness = Doneness.WellDone, MinutesPerKg = 40, TargetCoreC = 74 } },
        };
        var turkey = Of("Turkey", Step("Brine it.", 20), Wait("In the fridge.", Day, 12 * 60, 2 * Day), new RecipeStep { Text = "Roast.", Timing = new StepTiming { Kind = StepTimingKind.RoastGuide, RoastStage = RoastStage.Oven } });
        turkey.RoastProfileId = "t";
        var plan = CookPlanner.Plan(Input(turkey, At(19, 18), At(14, 9)) with { Profile = profile, WeightGrams = 3000, Doneness = Doneness.WellDone });
        Assert.Equal(At(19, 15, 30), plan.Steps[2].StartTime.ToDateTimeOffset());
        Assert.Equal(At(18, 18), Starts(plan, 1));
    }

    [Fact]
    public void A_meal_of_several_dishes_keeps_its_numbers_whatever_is_done()
    {
        var salad = Of("Salad", Step("Chop it.", 15));
        var slaw = Of("Pickles", Step("Slice.", 10), Wait("Pickle them.", Day, 12 * 60, 4 * Day, "Make the pickles"), Step("Drain."));
        var main = Input(Pizza(), At(19, 18, 30), At(14, 9));
        CookPlan Of_(params (int Step, DateTimeOffset At)[] done) =>
            CookPlanner.Together(main, [main with { Recipe = salad }, main with { Recipe = slaw }], new CookedSoFar(1, done.ToDictionary(d => d.Step, d => d.At)));

        var plan = Of_();
        Assert.Equal([("Pizza", "Make the dough"), ("Pickles", "Make the pickles"), ("", "")], plan.Parts.Select(p => (p.Dish, p.Name)));
        Assert.Equal(At(18, 18), Starts(plan, 2));
        var wait = plan.Steps.Single(s => s.Dish == "Pickles" && s.Timing.Kind == StepTimingKind.LongWait);
        Assert.Equal(2, wait.Part);
        Assert.All(plan.Steps.Where(s => s.Dish == "Salad"), s => Assert.Equal(3, s.Part));

        // The pickles were made first, days early: they're still part 2, and every step is where it was.
        var after = Of_((wait.Number, At(16, 9)));
        Assert.Equal(plan.Steps.Select(s => s.Text), after.Steps.Select(s => s.Text));
        Assert.Equal(At(16, 9), after.Parts[1].DoneTime.ToDateTimeOffset());
        Assert.Null(after.Parts[0].DoneTime);
    }

    [Fact]
    public void One_cooked_by_itself_is_ready_when_its_waits_say_not_when_it_was_to_be_eaten()
    {
        CookPlan Of_(DateTimeOffset? serve, DateTimeOffset now, params (int Step, DateTimeOffset At)[] done) =>
            CookPlanner.TogetherWhenReady(Input(Pizza(), serve, now, At(16, 14)), [], new CookedSoFar(1, done.ToDictionary(d => d.Step, d => d.At)));

        // For tonight, before it had a wait. In the fridge at 4:15 pm on the 16th: dinner nearest to 3 days on is the 19th's.
        foreach (var now in new[] { At(16, 16), At(18, 9), At(19, 15) })
        {
            var plan = Of_(At(16, 18, 30), now, (6, At(16, 16, 15)));
            Assert.Null(plan.ReadyTime);
            Assert.Equal((At(19, 18, 30), At(19, 16)), (plan.ServeTime.ToDateTimeOffset(), Starts(plan, 2)));
        }

        // Never given a time: when it was put in, not when it's asked, says.
        Assert.Equal(Starts(Of_(null, At(16, 17), (6, At(16, 16, 15))), 2), Starts(Of_(null, At(18, 17), (6, At(16, 16, 15))), 2));
        // One that can still be on time is left alone.
        Assert.Equal(At(19, 19), Of_(At(19, 19), At(16, 17), (6, At(16, 16, 15))).ServeTime.ToDateTimeOffset());
        // Not in the fridge yet.
        Assert.Null(Of_(At(16, 18, 30), At(16, 17)).ReadyTime);
    }

    [Fact]
    public void An_early_part_left_undone_is_put_off_and_what_follows_goes_with_it()
    {
        var bread = Of("Bread", Step("Feed it.", 10), Wait("Leave it.", Day, 18 * 60, 30 * 60), Step("Mix.", 30), Wait("Prove it.", Day, 12 * 60, 2 * Day), Step("Bake.", 45));
        var plan = CookPlanner.TogetherWhenReady(Input(bread, At(16, 18, 30), At(19, 10)), [], new CookedSoFar(1, new Dictionary<int, DateTimeOffset> { [2] = At(15, 9) }));
        Assert.Null(plan.ReadyTime);
        Assert.Equal(19, TimeZoneInfo.ConvertTime(Starts(plan, 2), Brisbane).Day);
        Assert.InRange(Starts(plan, 3) - plan.Parts[1].EndTime.ToDateTimeOffset(), TimeSpan.FromHours(12), TimeSpan.FromDays(2));
        Assert.True(CookOverDays.GoingSince(Done(plan, 2, At(15, 9)), At(16, 9)));
        Assert.False(CookOverDays.GoingSince(Done(plan, 2, At(15, 9)), At(18, 9)));

        static CookPlan Done(CookPlan plan, int step, DateTimeOffset at)
        {
            plan.Steps[step - 1].DoneTime = Google.Protobuf.WellKnownTypes.Timestamp.FromDateTimeOffset(at);
            return plan;
        }
    }

    [Fact]
    public void A_part_started_now_waits_for_its_oven_too()
    {
        var bread = Of("Bread", Step("Toast the seeds.", 15, 180), Wait("Prove.", Day, 12 * 60, 2 * Day), Step("Bake.", 40, 230));
        var now = At(14, 9);
        var plan = CookPlanner.Plan(Input(bread, null, now, start: now));
        Assert.Equal((now, now, now), (plan.StartTime.ToDateTimeOffset(), Starts(plan, 1), plan.Heat[0].Time.ToDateTimeOffset()));
        Assert.Equal(now.AddMinutes(20), plan.Steps[0].StartTime.ToDateTimeOffset());

        // Its last part, baked today.
        var last = CookPlanner.Plan(Input(bread, null, now, start: now, from: 2, known: new PartKnown(1, now.AddDays(-1))));
        Assert.Equal((now, now.AddMinutes(20)), (last.StartTime.ToDateTimeOffset(), last.Steps[^1].StartTime.ToDateTimeOffset()));
    }
}
