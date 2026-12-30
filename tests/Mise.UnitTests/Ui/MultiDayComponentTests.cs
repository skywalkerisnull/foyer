using AngleSharp.Dom;
using Google.Protobuf.WellKnownTypes;
using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Household.V1;
using Mise.Contracts.Plans.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Cooking;
using Mise.Server.Plans;
using Mise.Server.Web;
using Mise.Server.Web.Components.Cooking;
using Mise.Server.Web.Components.Cooking.Session;
using Mise.Server.Web.Components.Partials;
using Mise.Server.Web.Components.Plan;
using static Mise.UnitTests.Web.PlanSamples;

namespace Mise.UnitTests.Ui;

/// <summary>What's cooked over days (ADR-0011) on the plan, the shopping list, the start sheet and in cook mode.</summary>
public class MultiDayComponentTests
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane");

    private static DateTimeOffset At(int day, int hour, int minute = 0) => new(2026, 12, day, hour, minute, 0, TimeSpan.FromHours(10));
    private static Timestamp Stamp(int day, int hour, int minute = 0) => Timestamp.FromDateTimeOffset(At(day, hour, minute));

    private static string Text(IElement e) => string.Join(" ", e.TextContent.Split((char[])[' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries));

    // Friday's pizza, whose dough is made on Tuesday.
    private static MealPart Dough(Action<MealPart>? change = null)
    {
        var part = new MealPart
        {
            EntryId = "pie", Number = 1, Title = "Make the dough for Friday's pizza", Name = "Make the dough", Date = "2026-12-22", StartTime = Stamp(22, 18), Minutes = 95, EarliestTime = Stamp(22, 14), LatestTime = Stamp(23, 14),
            WaitMinutes = 3 * 1440 - 200, WaitPlace = WaitPlace.Fridge, MealDate = "2026-12-25", MealSlot = MealSlot.Dinner, MealTitle = "Pizza", RecipeId = "r-pizza",
        };
        change?.Invoke(part);
        return part;
    }

    private static PlanModel Plan(MealPart part, Action<MealEntry>? change = null, DateOnly? today = null)
    {
        var week = Week();
        var pizza = Entry("pie", "2026-12-25", "Pizza", MealKind.Recipe);
        pizza.RecipeId = "r-pizza";
        pizza.Parts.Add(part);
        change?.Invoke(pizza);
        week.Entries.Add(pizza);
        week.EarlyParts.Add(part);
        return PlanView.Build(week, null, today ?? new DateOnly(2026, 12, 20), canPlan: true, [], null);
    }

    private static Task<IElement> DayAsync(PlanModel plan, DateOnly date, CookSession? cooking = null) => UiRenderer.RenderAsync<DayPanel>(new Dictionary<string, object?>
    {
        ["Model"] = DayPanelModel.From(plan, date, new Dictionary<string, string>()) with { Cooking = cooking is null ? new Dictionary<string, CookSession>() : new Dictionary<string, CookSession> { [cooking.MealEntryId] = cooking } },
        ["Open"] = true,
    });

    [Fact]
    public async Task An_early_part_is_on_its_own_day_on_the_phone_and_the_board()
    {
        var root = await UiRenderer.RenderAsync<PlanBody>(new Dictionary<string, object?> { ["Model"] = Plan(Dough()) });

        var line = Assert.Single(root.QuerySelectorAll(".tile__ahead"));
        Assert.Equal("Make the dough for Friday's pizza", Text(line));
        Assert.Equal("2026-12-22", line.Closest(".tile")!.GetAttribute("data-date"));
        var cell = Assert.Single(root.QuerySelectorAll(".board__part"));
        Assert.Equal("/mise/plan/2026-12-19/day/2026-12-22", cell.GetAttribute("href"));
        Assert.Contains("board--ahead", root.QuerySelector(".board")!.ClassName);
        Assert.Empty(root.QuerySelectorAll(".ahead")); // it's not today

        var done = await UiRenderer.RenderAsync<PlanBody>(new Dictionary<string, object?> { ["Model"] = Plan(Dough(p => p.DoneTime = Stamp(22, 20))) });
        Assert.EndsWith("· done", Text(done.QuerySelector(".tile__ahead")!), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Today_it_is_under_tonight_with_a_way_to_start_it_until_its_done()
    {
        var tuesday = new DateOnly(2026, 12, 22);
        var root = await UiRenderer.RenderAsync<PlanBody>(new Dictionary<string, object?> { ["Model"] = Plan(Dough(), today: tuesday) });
        var ahead = Assert.Single(root.QuerySelectorAll(".ahead"));
        Assert.Contains("6:00 pm · 1 h 35 min, then about 3 days in the fridge", Text(ahead), StringComparison.Ordinal);
        Assert.Equal("/mise/recipes/r-pizza/prep?entry=pie&week=2026-12-25&early=1", ahead.QuerySelector("a")!.GetAttribute("href"));

        root = await UiRenderer.RenderAsync<PlanBody>(new Dictionary<string, object?> { ["Model"] = Plan(Dough(p => p.DoneTime = Stamp(22, 9)), today: tuesday) });
        Assert.Empty(root.QuerySelectorAll(".ahead"));
    }

    [Fact]
    public async Task Its_days_sheet_starts_it_says_its_done_and_moves_it_within_its_wait()
    {
        var root = await DayAsync(Plan(Dough(p => p.Moved = true)), new DateOnly(2026, 12, 22));
        var card = root.QuerySelector(".part")!;
        Assert.NotNull(card.QuerySelector("form[action='/mise/plan/entries/pie/parts/1/done'] input[name=date][value='2026-12-22']"));
        var on = card.QuerySelector("form[action='/mise/plan/entries/pie/parts/1/move'] input[name=on]")!;
        Assert.Equal(("2026-12-22", "2026-12-22", "2026-12-23"), (on.GetAttribute("value"), on.GetAttribute("min"), on.GetAttribute("max")));
        Assert.Equal("18:00", card.QuerySelector("form[action$='/move'] input[name=at]")!.GetAttribute("value"));
        Assert.Contains("Any time from Tue 22, 2:00 pm to Wed 23, 2:00 pm.", Text(card), StringComparison.Ordinal);
        Assert.NotNull(card.QuerySelector("input[type=hidden][name=usual]"));

        // Too late for its wait: not "then about 20 hours in the fridge".
        root = await DayAsync(Plan(Dough(p => (p.Late, p.WaitMinutes) = (true, 1200))), new DateOnly(2026, 12, 22));
        Assert.Equal("6:00 pm · 1 h 35 min", Text(root.QuerySelector(".part .entry__title .muted")!));

        // Being cooked: the steps are ticked off there.
        root = await DayAsync(Plan(Dough()), new DateOnly(2026, 12, 22), new CookSession { Id = "s9", MealEntryId = "pie" });
        Assert.Equal("/mise/cook/sessions/s9", root.QuerySelector(".part a.btn")!.GetAttribute("href"));
        Assert.Empty(root.QuerySelectorAll(".part form[action$='/done']"));

        root = await DayAsync(Plan(Dough(p => p.DoneTime = Stamp(22, 20))), new DateOnly(2026, 12, 22));
        Assert.NotNull(root.QuerySelector(".part input[type=hidden][name=undo]"));
        Assert.Empty(root.QuerySelectorAll(".part form[action$='/move']"));
    }

    [Fact]
    public async Task The_meal_links_its_early_part_and_one_planned_too_late_says_the_soonest()
    {
        var friday = new DateOnly(2026, 12, 25);
        var root = await DayAsync(Plan(Dough()), friday);
        var link = root.QuerySelector(".meal-parts a")!;
        Assert.Equal("Make the dough: Tuesday 22, 6:00 pm", Text(link));
        Assert.Equal("/mise/plan/2026-12-19/day/2026-12-22", link.GetAttribute("href"));
        Assert.Empty(root.QuerySelectorAll(".part__late"));

        var late = Plan(Dough(p => p.Late = true), e => e.ReadyFrom = "2026-12-27");
        Assert.Contains("Not ready by Friday: Sunday 27 at the soonest", Text((await DayAsync(late, friday)).QuerySelector(".part__late")!), StringComparison.Ordinal);
        Assert.Contains("Sunday 27", Text((await UiRenderer.RenderAsync<PlanBody>(new Dictionary<string, object?> { ["Model"] = late })).QuerySelector(".tile__ahead--late")!), StringComparison.Ordinal);
        // It can still be cooked.
        Assert.NotNull((await DayAsync(late, friday)).QuerySelector("a[href^='/mise/recipes/r-pizza/prep?entry=pie']"));
    }

    [Fact]
    public async Task The_shopping_list_says_whats_needed_before_its_meal()
    {
        var flour = new ShoppingItem { Key = "flour", Name = "bakers flour", NeededBy = "2026-12-22" };
        var meal = Entry("pie", "2026-12-27", "Pizza", MealKind.Recipe);
        meal.RecipeId = "r-pizza";
        var root = await UiRenderer.RenderAsync<ShoppingListView>(new Dictionary<string, object?>
        {
            ["WeekStart"] = WeekStart, ["Items"] = new[] { flour }, ["Meals"] = new[] { new ShoppingMeal { Entry = meal, ServingsToBuy = 4, EarlyPartOnly = true } }, ["CanPlan"] = true,
        });
        Assert.Equal("Needed by Tue 22", Text(root.QuerySelector(".shopping-item__by")!));
        Assert.Contains("Only what's needed to start it", Text(root.QuerySelector(".shopping-meal")!), StringComparison.Ordinal);
        Assert.Empty(root.QuerySelectorAll("[data-freezer-stepper], .shopping-meal__adjust-form"));

        // Usually at home: it says so where that's asked.
        flour.Check = ShoppingItemCheck.Staple;
        root = await UiRenderer.RenderAsync<ShoppingListView>(new Dictionary<string, object?> { ["WeekStart"] = WeekStart, ["Items"] = new[] { flour }, ["CanPlan"] = true });
        Assert.EndsWith("· needed by Tue 22", Text(root.QuerySelector(".shopping-check__where")!), StringComparison.Ordinal);
    }

    private static Recipe Pizza()
    {
        var r = new Recipe { Id = "r-pizza", Title = "Pizza", Servings = 4 };
        r.Method.Add(new RecipeStep { Text = "Mix and knead.", Timing = new StepTiming { Kind = StepTimingKind.Fixed, Minutes = 95 } });
        r.Method.Add(new RecipeStep { Text = "Into the fridge.", Timing = new StepTiming { Kind = StepTimingKind.LongWait, WaitMinutes = 3 * 1440, ShortestMinutes = 2 * 1440, LongestMinutes = 3 * 1440, WaitPlace = WaitPlace.Fridge, PartName = "Make the dough" } });
        r.Method.Add(new RecipeStep { Text = "Take the balls out.", Timing = new StepTiming { Kind = StepTimingKind.Fixed, Minutes = 120 } });
        r.Method.Add(new RecipeStep { Text = "Shape and bake.", Timing = new StepTiming { Kind = StepTimingKind.Fixed, Minutes = 30 } });
        return r;
    }

    private static CookPlan CookPlan(DateTimeOffset now, int part = 1, DateTimeOffset? done = null) => CookOverDays.Plan(
        new CookPlanInput(Pizza(), null, 4, 0, Doneness.Unspecified, At(25, 18, 30), null, now) { Days = new OverDays { Zone = Zone, EarlyAt = new(18, 0), EatAt = new(18, 30), Known = done is { } d ? [new PartKnown(1, d)] : [] } }, [], part, null)!.Value.Plan;

    [Fact]
    public async Task The_start_sheet_asks_where_youre_up_to_and_which_day_to_eat()
    {
        var now = At(25, 15);
        var entry = Entry("pie", "2026-12-25", "Pizza", MealKind.Recipe);
        entry.RecipeId = "r-pizza";
        var choices = StartCookingModel.Resolve(new StartCookingQuery { Entry = "pie" }, Pizza(), null, [], now, Zone, entry, overDays: true);
        Assert.Equal(("at", "18:30", new DateOnly(2026, 12, 25), 0), (choices.When, choices.Serve, choices.On, choices.Part));

        // Nobody said the dough was made, but it must have been.
        var model = new StartCookingModel(Pizza(), null, [], choices, CookPlan(now, 0), new Dictionary<string, string>(), now, Zone) { Entry = entry };
        Assert.Equal(2, model.StartsAt);
        Assert.Equal(2, model.StartRequest()!.StartPart);
        var root = await UiRenderer.RenderAsync<StartCookingSheet>(new Dictionary<string, object?> { ["Model"] = model });
        Assert.Equal(["Make the dough Done already", "The last part Friday 25, 4:00 pm"], root.QuerySelectorAll(".start-sheet__parts label").Select(l => Text(l).Replace("doughDone", "dough Done", StringComparison.Ordinal).Replace("partFri", "part Fri", StringComparison.Ordinal)));
        Assert.True(root.QuerySelector("input[name=part][value='2']")!.HasAttribute("checked"));
        Assert.Equal("2026-12-25", root.QuerySelector("input[type=date][name=on]")!.GetAttribute("value"));

        // Off the plan it starts now, and a day gone by is refused in words.
        Assert.Equal("now", StartCookingModel.Resolve(new StartCookingQuery(), Pizza(), null, [], now, Zone, overDays: true).When);
        Assert.Contains("gone by", StartCookingModel.Resolve(new StartCookingQuery { When = "at", On = "2026-12-24", Serve = "18:00" }, Pizza(), null, [], now, Zone, overDays: true).Errors["serve"], StringComparison.Ordinal);
        // One day's cooking is as it was: no day asked, and the day in an address ignored.
        var usual = StartCookingModel.Resolve(new StartCookingQuery { On = "2026-12-29", Part = "2" }, Pizza(), null, [], At(25, 10), Zone);
        Assert.Equal((false, 0, At(25, 18, 30)), (usual.OverDays, usual.Part, usual.Request!.ServeTime));
    }

    [Fact]
    public async Task The_timeline_is_headed_by_day()
    {
        var root = await UiRenderer.RenderAsync<CookTimeline>(new Dictionary<string, object?> { ["Rows"] = CookPlanText.Rows(CookPlan(At(20, 9)), null, Zone) });
        Assert.Equal(["Tuesday 22", "Friday 25"], root.QuerySelectorAll(".cook-timeline__day").Select(Text));
    }

    private static CookSession Session(DateTimeOffset now, bool rested)
    {
        var plan = CookPlan(now, done: rested ? At(22, 20) : null);
        if (rested) foreach (var step in plan.Steps.Where(s => s.Part == 1)) (step.DoneByPersonId, step.DoneTime) = ("mum", Stamp(22, 20));
        return new CookSession { Id = "s1", Title = "Pizza", RecipeId = "r-pizza", MealEntryId = "pie", Servings = 4, State = CookSessionState.Active, Plan = plan, Resting = rested };
    }

    private static Task<IElement> CookAsync(CookSession session, DateTimeOffset now, int? step = null) => UiRenderer.RenderAsync<CookLive>(new Dictionary<string, object?>
    {
        ["Model"] = CookSessionModel.Create(session, [new Person { Id = "mum", Name = "Mum", IsMe = true, Portion = 1 }], CookView.Step, step, now, Zone),
    });

    [Fact]
    public async Task The_wait_is_where_you_stop_for_now()
    {
        var root = await CookAsync(Session(At(22, 19), rested: false), At(22, 19), step: 2);
        var phone = root.QuerySelector(".cook-phone")!;
        Assert.Contains("2 to 3 days in the fridge", Text(phone), StringComparison.Ordinal);
        Assert.Contains("The next part is Friday 25, 4:00 pm.", Text(phone), StringComparison.Ordinal);
        Assert.Equal("Done for now", Text(root.QuerySelector("#next")!));
        Assert.Equal("Next", Text((await CookAsync(Session(At(22, 19), rested: false), At(22, 19), step: 1)).QuerySelector("#next")!));
    }

    [Fact]
    public async Task Between_parts_it_says_when_the_next_is_and_carries_on_there()
    {
        var root = await CookAsync(Session(At(23, 9), rested: true), At(23, 9));
        var resting = root.QuerySelector(".cook-resting")!;
        Assert.Contains("Next: Friday 25, 4:00 pm", Text(resting), StringComparison.Ordinal);
        Assert.Contains("Take the balls out.", Text(resting), StringComparison.Ordinal);
        Assert.Equal("/mise/cook/sessions/s1/steps/3/claim", resting.QuerySelector("#carry-on")!.Closest("form")!.GetAttribute("action"));
        Assert.Empty(root.QuerySelectorAll(".cook-phone, .cook-nav"));
        // It says so only to someone who will be.
        Assert.DoesNotContain("reminds", Text(resting), StringComparison.Ordinal);
        var told = Session(At(23, 9), rested: true);
        told.RemindsMe = true;
        Assert.Contains("Mise reminds you when it's time", Text((await CookAsync(told, At(23, 9))).QuerySelector(".cook-resting")!), StringComparison.Ordinal);
        Assert.NotNull(resting.QuerySelector("form[action='/mise/cook/sessions/s1/steps/2/complete'] input[name=reopen]"));
    }

    [Theory]
    [InlineData(60, "about 1 hour")]
    [InlineData(35 * 60, "about 35 hours")]
    [InlineData(3 * 1440 - 200, "about 3 days")]
    public void About_how_long(int minutes, string said) => Assert.Equal(said, WaitText.About(minutes));
}
