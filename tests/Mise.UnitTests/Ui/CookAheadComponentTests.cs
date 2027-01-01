using AngleSharp.Dom;
using Google.Protobuf.WellKnownTypes;
using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Plans.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server;
using Mise.Server.Plans;
using Mise.Server.Web;
using Mise.Server.Web.Components.Plan;
using Mise.UnitTests.Web;
using static Mise.UnitTests.Web.PlanSamples;

namespace Mise.UnitTests.Ui;

/// <summary>Meals cooked ahead (ADR-0019) on the day they're cooked, the days they're eaten, the add sheet and the start sheet.</summary>
public class CookAheadComponentTests
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane");
    private static readonly DateOnly Sunday = new(2026, 12, 20), Monday = new(2026, 12, 21), Tuesday = new(2026, 12, 22);

    private static Timestamp Stamp(int day, int hour, int minute = 0) => Timestamp.FromDateTimeOffset(new DateTimeOffset(2026, 12, day, hour, minute, 0, TimeSpan.FromHours(10)));

    private static string Text(IElement e) => string.Join(" ", e.TextContent.Split((char[])[' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries));

    private static MealPrep Prep(Action<MealPrep>? change = null)
    {
        var prep = new MealPrep { EntryId = "quiche", Title = "Zucchini Quiche", Date = "2026-12-20", StartTime = Stamp(20, 15), ReadyTime = Stamp(20, 16, 35), Servings = 10, Makes = "2 quiches", RecipeId = "r-quiche" };
        for (var day = 21; day <= 25; day++) prep.Eaten.Add(new MealDay { Date = $"2026-12-{day}", Slot = MealSlot.Lunch });
        change?.Invoke(prep);
        return prep;
    }

    // Lunches Monday to Friday, all cooked on Sunday.
    private static PlanModel Plan(DateOnly today, bool cooked = false, bool canPlan = true, string? clash = null, Action<MealPrep>? change = null)
    {
        var week = Week();
        var quiche = Entry("quiche", "2026-12-21", "Zucchini Quiche", MealKind.Recipe, slot: MealSlot.Lunch);
        (quiche.RecipeId, quiche.Cooked, quiche.CookAhead) = ("r-quiche", cooked, new CookAhead { Date = "2026-12-20", StartTime = "15:00", ReadyTime = cooked ? null : Stamp(20, 16, 35) });
        for (var day = 22; day <= 25; day++)
        {
            quiche.Leftovers.Add(new LeftoversUse { EntryId = $"q{day}", Date = $"2026-12-{day}", Servings = 2 });
            var later = Entry($"q{day}", $"2026-12-{day}", "Leftovers: Zucchini Quiche", MealKind.Leftovers, slot: MealSlot.Lunch);
            (later.LeftoversOfEntryId, later.LeftoversSourceDate, later.LeftoversCookedDate, later.LeftoversMade) = ("quiche", "2026-12-21", "2026-12-20", cooked);
            week.Entries.Add(later);
        }

        week.Entries.Add(quiche);
        week.Preps.Add(Prep(p => { p.Cooked = cooked; change?.Invoke(p); }));
        if (clash is not null) week.PrepClashes.Add(new PrepClash { Date = "2026-12-20", Message = clash });
        return PlanView.Build(week, null, today, canPlan, [], null) with { CanMarkCooked = canPlan };
    }

    private static Task<IElement> DayAsync(PlanModel plan, DateOnly date) => UiRenderer.RenderAsync<DayPanel>(new Dictionary<string, object?> { ["Model"] = DayPanelModel.From(plan, date, new Dictionary<string, string>()), ["Open"] = true });

    [Theory]
    [InlineData(new[] { "21:Lunch", "22:Lunch", "23:Lunch", "24:Lunch", "25:Lunch" }, "for lunch Monday to Friday")]
    [InlineData(new[] { "21:Lunch" }, "for Monday's lunch")]
    [InlineData(new[] { "21:Lunch", "22:Lunch" }, "for lunch Monday and Tuesday")]
    [InlineData(new[] { "21:Lunch", "23:Lunch", "25:Lunch" }, "for lunch Monday, Wednesday and Friday")]
    [InlineData(new[] { "21:Dinner", "22:Lunch", "23:Lunch" }, "for dinner Monday and lunch Tuesday and Wednesday")]
    [InlineData(new[] { "27:Dinner" }, "for dinner Sun 27 Dec")]
    public void What_its_for_is_said_plainly(string[] eaten, string said)
    {
        var prep = Prep(p =>
        {
            p.Eaten.Clear();
            p.Eaten.AddRange(eaten.Select(e => e.Split(':')).Select(e => new MealDay { Date = $"2026-12-{e[0]}", Slot = System.Enum.Parse<MealSlot>(e[1]) }));
        });
        Assert.Equal(said, PrepText.For(prep));
    }

    [Fact]
    public async Task The_day_its_cooked_has_a_card_of_its_own()
    {
        var root = await DayAsync(Plan(Sunday), Sunday);

        var card = Assert.Single(root.QuerySelectorAll(".prep"));
        Assert.Equal("Meal prep: Zucchini Quiche", Text(card.QuerySelector("h3")!));
        Assert.Contains("2 quiches · for lunch Monday to Friday", Text(card), StringComparison.Ordinal);
        Assert.Contains("Start at 3:00 pm · ready about 4:35 pm", Text(card), StringComparison.Ordinal);
        var start = card.QuerySelectorAll("a").Single(a => Text(a) == "Start cooking");
        Assert.Equal("/mise/recipes/r-quiche/prep?entry=quiche&week=2026-12-21", start.GetAttribute("href"));
        Assert.NotNull(card.QuerySelector("form[action='/mise/plan/entries/quiche/cook']"));
        // Every form of it can be changed without script, and says who it is.
        Assert.Equal(2, card.QuerySelectorAll("form[action='/mise/plan/entries/quiche/cook-ahead']").Length);
        // It's no meal of Sunday's.
        Assert.DoesNotContain(root.QuerySelectorAll(".planned"), p => Text(p).Contains("Quiche", StringComparison.Ordinal));
        Assert.Empty(root.QuerySelectorAll("[data-oven-clash]"));
    }

    [Fact]
    public async Task Two_heats_at_once_are_warned_of_and_nothing_is_blocked()
    {
        const string said = "Zucchini Quiche wants the oven at 200 °C and Roast Lamb wants it at 180 °C, both about 4:15 pm.";
        var root = await DayAsync(Plan(Sunday, clash: said), Sunday);
        Assert.Equal(said, Text(Assert.Single(root.QuerySelectorAll("[data-oven-clash]"))));
        Assert.Contains(root.QuerySelectorAll(".prep a"), a => Text(a) == "Start cooking");
    }

    [Fact]
    public async Task The_days_its_eaten_have_nothing_to_cook()
    {
        var monday = await DayAsync(Plan(Sunday), Monday);
        var meal = monday.QuerySelectorAll(".planned").Single(p => Text(p).Contains("Zucchini Quiche", StringComparison.Ordinal));
        Assert.DoesNotContain(meal.QuerySelectorAll("a, button"), a => Text(a) == "Start cooking");
        var link = Assert.Single(meal.QuerySelectorAll("[data-cooked-ahead] a"));
        Assert.Equal(("Cooked ahead on Sunday", "/mise/plan/2026-12-19/day/2026-12-20"), (Text(link), link.GetAttribute("href")));
        Assert.Contains(meal.QuerySelectorAll("button"), b => Text(b) == "Cook it on the day");

        var tuesday = await DayAsync(Plan(Sunday), Tuesday);
        var later = tuesday.QuerySelectorAll(".planned").Single(p => Text(p).Contains("Quiche", StringComparison.Ordinal));
        Assert.Equal(("Zucchini Quiche", "Meal prep", "Cooked ahead on Sunday"), (Text(later.QuerySelector("h3")!), Text(later.QuerySelector(".chip")!), Text(later.QuerySelector("[data-cooked-ahead] a")!)));
    }

    [Fact]
    public async Task Once_cooked_it_says_when_and_cant_be_changed()
    {
        var plan = Plan(Sunday, cooked: true);
        var meal = (await DayAsync(plan, Monday)).QuerySelectorAll(".planned").Single(p => Text(p).Contains("Zucchini Quiche", StringComparison.Ordinal));
        Assert.Equal(("Meal prep", "Cooked Sunday"), (Text(meal.QuerySelector(".chip")!), Text(meal.QuerySelector("[data-cooked-ahead] a")!)));
        Assert.Contains("Serves 4 + 8 for Tuesday to Friday", Text(meal), StringComparison.Ordinal);
        Assert.DoesNotContain("Had it", Text(meal), StringComparison.Ordinal);
        Assert.Empty(meal.QuerySelectorAll("[data-cook-ahead]"));

        var after = (await DayAsync(Plan(Tuesday, cooked: true), Monday)).QuerySelectorAll(".planned").Single(p => Text(p).Contains("Zucchini Quiche", StringComparison.Ordinal));
        Assert.Contains("Had it", Text(after), StringComparison.Ordinal);

        var sunday = Assert.Single((await DayAsync(plan, Sunday)).QuerySelectorAll(".prep"));
        Assert.Equal("Cooked", Text(sunday.QuerySelector(".chip")!));
        Assert.Empty(sunday.QuerySelectorAll("form"));
    }

    [Theory]
    [InlineData(false, "Meal prep · cooked ahead on Sunday")]
    [InlineData(true, "Meal prep · cooked Sunday")]
    public async Task The_days_of_a_batch_look_alike_and_are_leftovers_only_underneath(bool cooked, string said)
    {
        var root = await UiRenderer.RenderAsync<PlanBody>(new Dictionary<string, object?> { ["Model"] = Plan(Sunday, cooked: cooked) });
        var cards = new[] { "quiche", "q22", "q23", "q24", "q25" }.Select(id => root.QuerySelector($".board__card[data-entry-id='{id}']")!).ToList();
        Assert.All(cards, c => Assert.Equal(("Zucchini Quiche", said), (Text(c.QuerySelector(".board__title")!), Text(c.QuerySelector(".board__sub")!))));
        Assert.Single(cards.Select(c => c.QuerySelector(".mag")!.OuterHtml).Distinct());

        // Cooked on its first day, the others are its leftovers as ever.
        var plain = new MealEntry { Kind = MealKind.Leftovers, RecipeTitle = "Leftovers: Ragu", LeftoversSourceDate = "2026-12-21", LeftoversCookedDate = "2026-12-21" };
        Assert.Equal(("Leftovers: Ragu", "Leftovers from Monday"), (MealText.Title(plain), MealText.Detail(plain)));
    }

    [Fact]
    public async Task The_days_offered_are_those_it_would_keep_from_and_the_line_says_why()
    {
        var week = Week();
        var stew = Entry("stew", "2026-12-25", "Barley Stew", MealKind.Recipe);
        stew.RecipeId = "r-stew";
        week.Entries.Add(stew);
        var root = await DayAsync(PlanView.Build(week, null, Sunday, true, [], null), new DateOnly(2026, 12, 25));
        var form = root.QuerySelector("[data-cook-ahead='stew']")!;
        Assert.Equal("Cook ahead", Text(form.QuerySelector("summary")!));
        Assert.Equal(["Tuesday 22", "Wednesday 23", "Thursday 24"], form.QuerySelectorAll("option").Select(Text));
        Assert.Equal("2026-12-24", form.QuerySelector("option[selected]")!.GetAttribute("value"));
        Assert.Contains("Kept in the fridge for up to 3 days; cook it for the freezer to go earlier.", Text(form.QuerySelector(".field__hint")!), StringComparison.Ordinal);
        Assert.Equal(ServeTimes.ToText(MiseSettings.EarlyStepsAt.Usually()), form.QuerySelector("input[name=at]")!.GetAttribute("value"));
        Assert.DoesNotContain("Cook it on the day", Text(form), StringComparison.Ordinal);

        // Who can't change the plan isn't offered it.
        var child = await DayAsync(PlanView.Build(week, null, Sunday, false, [], null), new DateOnly(2026, 12, 25));
        Assert.Empty(child.QuerySelectorAll("[data-cook-ahead]"));
    }

    [Fact]
    public async Task The_phone_the_board_and_today_all_say_its_to_be_cooked()
    {
        var root = await UiRenderer.RenderAsync<PlanBody>(new Dictionary<string, object?> { ["Model"] = Plan(Sunday) });
        var today = Assert.Single(root.QuerySelectorAll(".ahead"));
        Assert.Contains("Meal prep: Zucchini Quiche", Text(today), StringComparison.Ordinal);
        var coming = await UiRenderer.RenderAsync<PlanBody>(new Dictionary<string, object?> { ["Model"] = Plan(new DateOnly(2026, 12, 19)) });
        Assert.Equal("Meal prep: Zucchini Quiche", Text(Assert.Single(coming.QuerySelectorAll(".tile__ahead"))));
        Assert.Empty(coming.QuerySelectorAll(".ahead"));
        Assert.Equal("Meal prep: Zucchini Quiche", Text(Assert.Single(root.QuerySelectorAll(".board__part"))));
        var board = root.QuerySelector(".board__card[data-entry-id='quiche']")!;
        Assert.Contains("cooked ahead on Sunday", Text(board), StringComparison.Ordinal);

        Assert.Empty((await UiRenderer.RenderAsync<PlanBody>(new Dictionary<string, object?> { ["Model"] = Plan(Sunday, cooked: true) })).QuerySelectorAll(".ahead"));
    }

    [Fact]
    public async Task Planning_it_for_several_days_offers_to_cook_it_all_before_them()
    {
        AddMealModel Model(string? cooking, DateOnly? ahead) => new("2026-12-19", Monday, MealSlot.Lunch, MealKind.Recipe, null, "r:q", [new AddChoice("r:q", "Zucchini Quiche", "Serves 6", Batchable: true)], [], null, null, null, null)
        {
            Today = new DateOnly(2026, 12, 14), BulkWeek = new DateOnly(2026, 12, 19), Cooking = cooking, AheadOn = ahead, Picks = ["r:q"],
            BulkDaysTicked = [.. Enumerable.Range(21, 5).Select(d => new BatchDay(new DateOnly(2026, 12, d), MealSlot.Lunch))],
        };
        Task<IElement> Picker(AddMealModel model) => UiRenderer.RenderAsync<BulkDayPicker>(new Dictionary<string, object?> { ["Model"] = model });

        var root = await Picker(Model(null, null));
        // Friday's are the sixth day on from Saturday.
        Assert.Equal(["Monday, its first day", "Sunday 20", "Saturday 19"], root.QuerySelectorAll("#ahead-on option").Select(Text));
        Assert.Null(root.QuerySelector("#ahead-at"));

        var chosen = await Picker(Model("once", Sunday));
        Assert.Equal("2026-12-20", chosen.QuerySelector("#ahead-on option[selected]")!.GetAttribute("value"));
        Assert.NotNull(chosen.QuerySelector("#ahead-at[name=aheadAt]"));
        Assert.NotNull(chosen.QuerySelector("[data-freeze-warning]")); // Thursday and Friday are past what the fridge keeps, from Sunday

        Assert.Null((await Picker(Model("each", Sunday))).QuerySelector("#ahead-on"));
    }

    [Fact]
    public void The_start_sheet_is_for_when_its_ready_on_the_day_its_cooked()
    {
        var meal = Entry("e1", "2026-12-21", "Spaghetti bolognese", MealKind.Recipe, slot: MealSlot.Lunch);
        (meal.RecipeId, meal.ServeTime, meal.CookAhead) = ("r1", "12:30", new CookAhead { Date = "2026-12-20", StartTime = "15:00", ReadyTime = Stamp(20, 16, 20) });
        StartCookingChoices At(int day, int hour) => StartCookingModel.Resolve(new StartCookingQuery { Entry = "e1" }, CookSamples.Bolognese(), null, CookSamples.People(), new DateTimeOffset(2026, 12, day, hour, 0, 0, TimeSpan.FromHours(10)), Zone, meal);

        var before = At(20, 9);
        Assert.Equal(("at", "16:20"), (before.When, before.Serve));
        Assert.Equal(Stamp(20, 16, 20).ToDateTimeOffset(), before.Request!.ServeTime);
        // Later than that, it's now, not tomorrow's lunch.
        Assert.Equal("now", At(20, 18).When);
        Assert.Equal("now", At(21, 9).When);
    }

    [Fact]
    public void Its_leftovers_are_offered_from_the_day_it_was_cooked()
    {
        var quiche = Entry("quiche", "2026-12-21", "Zucchini Quiche", MealKind.Recipe);
        quiche.CookAhead = new CookAhead { Date = "2026-12-19" };
        var (usable, _) = AddMealChoices.Leftovers(new DateOnly(2026, 12, 23), [quiche], 6, 3);
        Assert.Equal("Monday 21 · cooked Saturday: freeze it when you plate up", Assert.Single(usable).Sub);
        Assert.Empty(AddMealChoices.Leftovers(new DateOnly(2026, 12, 23), [quiche], 3, 3).Usable);
    }

    [Fact]
    public void Cooked_ahead_its_ready_and_not_eaten()
    {
        var plan = CookSamples.BolognesePlan();
        Assert.Equal("Start 5:10 pm · ready 6:30 pm", CookPlanText.Summary(plan, Zone, Sunday, ahead: true));
        Assert.Equal("Ready", CookPlanText.Rows(plan, null, Zone, ahead: true)[^1].Title);
        Assert.Equal("It's cooked", CookText.ReadyHeading(MealSlot.Lunch, ahead: true));
    }
}
