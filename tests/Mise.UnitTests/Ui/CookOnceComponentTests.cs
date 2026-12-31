using AngleSharp.Dom;
using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Plans.V1;
using Mise.Server.Web;
using Mise.Server.Web.Components.Cooking;
using Mise.Server.Web.Components.Cooking.Session;
using Mise.Server.Web.Components.Plan;
using Mise.UnitTests.Web;
using static Mise.UnitTests.Web.CookSamples;

namespace Mise.UnitTests.Ui;

/// <summary>Cooking once for two nights (ADR-0013): the offers on the plan and the day's sheet, and cooking and freezing for the later one.</summary>
public class CookOnceComponentTests
{
    private static readonly DateOnly Saturday = PlanSamples.Saturday;

    private static CookOncePair Pair(string first = "2026-12-22", string later = "2026-12-24", bool freeze = false, string firstId = "bolognese", string laterId = "again") => new()
    {
        RecipeId = "r-bolognese", RecipeTitle = "Spaghetti bolognese", Freeze = freeze, Etag = "tag",
        First = new CookOnceMeal { EntryId = firstId, Date = first, Slot = MealSlot.Dinner, Servings = 5 }, Later = new CookOnceMeal { EntryId = laterId, Date = later, Slot = MealSlot.Dinner, Servings = 4 },
    };

    private static PlanModel Plan(ListCookOnceResponse once, bool canPlan = true)
    {
        var week = PlanSamples.Week();
        var again = PlanSamples.Entry("again", "2026-12-24", "Spaghetti bolognese", MealKind.Recipe);
        again.RecipeId = "r-bolognese";
        week.Entries.Add(again);
        return PlanView.Build(week, null, Saturday, canPlan, [], null) with { CookOnce = once };
    }

    private static Task<IElement> PlanAsync(PlanModel model) => UiRenderer.RenderAsync<PlanBody>(new Dictionary<string, object?> { ["Model"] = model });

    private static Task<IElement> DayAsync(PlanModel model, DateOnly date) =>
        UiRenderer.RenderAsync<DayPanel>(new Dictionary<string, object?> { ["Model"] = DayPanelModel.From(model, date, new Dictionary<string, string>()), ["Open"] = false });

    private static string Text(IElement e) => string.Join(" ", e.TextContent.Split((char[])[' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries));

    private static string? Value(IElement form, string name) => form.QuerySelector($"input[name={name}]")?.GetAttribute("value");

    [Fact]
    public async Task The_plan_offers_to_cook_once_as_plain_forms()
    {
        var root = await PlanAsync(Plan(new() { Offers = { Pair() } }));

        // Once on the phone's part and once beside the board.
        Assert.Equal(2, root.QuerySelectorAll(".cook-once").Length);
        var card = root.QuerySelector(".plan-phone .cook-once")!;
        Assert.Contains("Cook Tuesday's Spaghetti bolognese for Thursday too", Text(card));
        Assert.Contains("One cook for 9 instead of two. Thursday's comes from the fridge.", Text(card));
        var yes = card.QuerySelector("form[action='/mise/plan/cook-once']")!;
        Assert.Equal("post", yes.GetAttribute("method"));
        Assert.NotNull(yes.QuerySelector("input[name=__RequestVerificationToken]"));
        Assert.Equal(("bolognese", "again", "tag", "2026-12-19"), (Value(yes, "first"), Value(yes, "later"), Value(yes, "etag"), Value(yes, "date")));
        Assert.Equal("Cook once", yes.QuerySelector("button")!.TextContent.Trim());
        var no = card.QuerySelector("form[action='/mise/plan/cook-once/decline']")!;
        Assert.NotNull(no.QuerySelector("input[name=__RequestVerificationToken]"));
        Assert.Equal("No thanks", no.QuerySelector("button")!.TextContent.Trim());
    }

    [Fact]
    public async Task Only_a_few_and_only_to_whoever_plans()
    {
        var many = new ListCookOnceResponse();
        for (var i = 0; i < 5; i++) many.Offers.Add(Pair(laterId: $"again{i}"));
        Assert.Equal(CookOnceText.MostShown, (await PlanAsync(Plan(many))).QuerySelectorAll(".plan-phone .cook-once__offer").Length);
        Assert.Empty((await PlanAsync(Plan(many, canPlan: false))).QuerySelectorAll(".cook-once"));
        Assert.Empty((await PlanAsync(Plan(new()))).QuerySelectorAll(".cook-once"));
        // Another week's are on that week's page.
        Assert.Empty((await PlanAsync(Plan(new() { Offers = { Pair("2027-01-05", "2027-01-06") } }))).QuerySelectorAll(".cook-once"));
    }

    [Fact]
    public async Task Each_meals_sheet_has_the_offer_then_what_was_accepted_with_undo()
    {
        var offered = Plan(new() { Offers = { Pair() } });
        foreach (var day in new[] { new DateOnly(2026, 12, 22), new DateOnly(2026, 12, 24) })
        {
            var sheet = await DayAsync(offered, day);
            Assert.Equal(Mise.Server.Plans.Weeks.ToText(day), Value(Assert.Single(sheet.QuerySelectorAll("form[action='/mise/plan/cook-once']")), "date"));
        }

        Assert.Empty((await DayAsync(offered, new DateOnly(2026, 12, 23))).QuerySelectorAll(".cook-once"));

        var accepted = Plan(new() { Accepted = { Pair() } });
        var first = (await DayAsync(accepted, new DateOnly(2026, 12, 22))).QuerySelector(".cook-once")!;
        Assert.StartsWith("Cooked for Thursday too", Text(first));
        var undo = first.QuerySelector("form[action='/mise/plan/cook-once/undo']")!;
        Assert.Equal("again", Value(undo, "later"));
        Assert.Equal("Undo", undo.QuerySelector("button")!.TextContent.Trim());
        Assert.StartsWith("Cooked with Tuesday's", Text((await DayAsync(accepted, new DateOnly(2026, 12, 24))).QuerySelector(".cook-once")!));
        // It isn't on the plan itself: the leftovers mark is.
        Assert.Empty((await PlanAsync(accepted)).QuerySelectorAll(".cook-once"));
    }

    [Fact]
    public void What_is_said_of_an_offer()
    {
        Assert.Equal("One cook for 9 instead of two. Freeze Thursday's 4 as you plate up.", CookOnceText.Saves(Pair(freeze: true), Saturday));
        Assert.Equal("Cook today's Spaghetti bolognese for Monday too", CookOnceText.Offer(Pair("2026-12-19", "2026-12-21"), Saturday));
        Assert.Equal("Cook Friday's Spaghetti bolognese for Sunday 27 too", CookOnceText.Offer(Pair("2026-12-25", "2026-12-27"), Saturday));
        var lunch = Pair();
        lunch.Later.Slot = MealSlot.Lunch;
        (lunch.First.WithTitle, lunch.Later.WithTitle) = ("Roast lamb", "Fish");
        Assert.Equal("Cook Tuesday's Spaghetti bolognese for Thursday's lunch too", CookOnceText.Offer(lunch, Saturday));
        Assert.StartsWith("With Roast lamb, then Fish. One cook", CookOnceText.Saves(lunch, Saturday));
    }

    private static MealEntry Meal(params LeftoversUse[] later)
    {
        var meal = new MealEntry { Id = "e1", RecipeId = Bolognese().Id, Date = "2026-12-20", Slot = MealSlot.Dinner, Servings = 4, Kind = MealKind.Recipe, Status = MealEntryStatus.Planned, Leftovers = { later } };
        meal.EatingIds.AddRange(["mum", "dad", "ella", "sam"]);
        return meal;
    }

    [Fact]
    public async Task The_start_sheet_cooks_enough_for_the_later_nights_too()
    {
        var meal = Meal(new LeftoversUse { EntryId = "a", Date = "2026-12-22", Servings = 4 }, new LeftoversUse { EntryId = "b", Date = "2026-12-24", Servings = 2 });
        var choices = StartCookingModel.Resolve(new StartCookingQuery { Entry = "e1", Extra = "3" }, Bolognese(), null, People(), At(14, 0), Zone, meal);
        Assert.Equal((4, 3, 6), (choices.Request!.Servings, choices.Request.Extra, choices.Request.Later));
        var model = new StartCookingModel(Bolognese(), null, People(), choices, BolognesePlan(13), choices.Errors, At(14, 0), Zone) { Entry = meal };
        Assert.Equal("4 + 3 to freeze + 6 for later", model.ServesText);
        var root = await UiRenderer.RenderAsync<StartCookingPanel>(new Dictionary<string, object?> { ["Model"] = model, ["Open"] = true });
        Assert.Equal("Plus 4 for Tuesday and 2 for Thursday, cooked with it.", Text(root.QuerySelector("#start-later")!));
        // Cooked from the recipe alone, it's for nobody's later night.
        Assert.Equal(0, StartCookingModel.Resolve(new StartCookingQuery(), Bolognese(), null, People(), At(14, 0), Zone).Later);
        // Never past what one cook makes, as the API has it.
        Assert.Equal(10, StartCookingModel.LaterServings(Meal(new LeftoversUse { Servings = 40 }), 90));
    }

    private static CookSession Freezing()
    {
        var session = AllDoneSession();
        (session.ExtraToFreeze, session.LaterServings) = (0, 4);
        session.FreezeNow.Add(new FreezeNow { Title = "Spaghetti bolognese", Portions = 4, Date = "2026-12-24", MealEntryId = "again" });
        return session;
    }

    private static Task<IElement> CookAsync(CookSession session, CookView view, int? step = null, bool may = true) =>
        UiRenderer.RenderAsync<CookLive>(new Dictionary<string, object?> { ["Model"] = CookSessionModel.Create(session, FlowPeople(), view, step, FlowNow, Zone) with { CanMarkCooked = may } });

    [Fact]
    public async Task The_last_step_says_what_to_freeze_and_leaves_it_to_the_finish_page()
    {
        var session = Freezing();
        session.Plan.Steps[8].DoneByPersonId = "";
        var last = await CookAsync(session, CookView.Step, 9);
        foreach (var id in new[] { "freeze-now", "d-freeze-now" }) Assert.Equal("Freeze now, as you plate up4 portions of Spaghetti bolognese for Thursday", Text(last.QuerySelector($"#{id}")!).Replace("up 4", "up4"));
        Assert.Equal("Done", last.QuerySelector("#next")!.TextContent.Trim());
        Assert.False(CookSessionModel.ReadyToFinish(session, 9, FlowNow));
        // Not before the food's on the plates, nor when there's nothing.
        Assert.Null((await CookAsync(session, CookView.Step, 8)).QuerySelector("#freeze-now"));
        session.FreezeNow.Clear();
        Assert.Null((await CookAsync(session, CookView.Step, 9)).QuerySelector("#freeze-now"));
        Assert.True(CookSessionModel.ReadyToFinish(session, 9, FlowNow));
    }

    [Fact]
    public async Task The_finish_page_freezes_the_later_nights_unless_told_not_to()
    {
        var root = await CookAsync(Freezing(), CookView.Finish);
        Assert.Contains("5 to eat, 4 for later.", Text(root.QuerySelector(".cook-finish__head p")!));
        var card = root.QuerySelector("form.cook-finish .k-freezer")!;
        Assert.Equal("4 portions to the freezer", card.QuerySelector("h3")!.TextContent.Trim());
        Assert.Contains("Freeze them now, as you plate up.", Text(card));
        Assert.Null(card.QuerySelector("input[name=freeze]"));
        Assert.Equal("1", Value(card, "later_posted"));
        var later = card.QuerySelector("input[name=freezeLater]")!;
        Assert.True(later.HasAttribute("checked"));
        Assert.Contains("Freeze 4 portions of Spaghetti bolognese for Thursday", Text(later.Closest("label")!));

        // With extra too, each has its own tick; another dish's extra goes along with the meal.
        var both = Freezing();
        both.ExtraToFreeze = 2;
        both.FreezeNow.Insert(0, new FreezeNow { Title = "Spaghetti bolognese", Portions = 2 });
        both.FreezeNow.Add(new FreezeNow { Title = "Garlic bread", Portions = 1 });
        card = (await CookAsync(both, CookView.Finish)).QuerySelector("form.cook-finish .k-freezer")!;
        Assert.Equal("7 portions to the freezer", card.QuerySelector("h3")!.TextContent.Trim());
        Assert.Equal("2", Value(card, "freeze"));
        Assert.NotNull(card.QuerySelector("input[name=freezeLater]"));
        Assert.Contains("And 1 portion of Garlic bread.", Text(card));

        // Somebody who can't mark it cooked is still told.
        var child = await CookAsync(Freezing(), CookView.Finish, may: false);
        Assert.NotNull(child.QuerySelector("#freeze-now"));
        Assert.Null(child.QuerySelector("input[name=freezeLater]"));
    }

    [Fact]
    public async Task Once_finished_it_says_whats_frozen_and_not_to_freeze_it()
    {
        var session = Freezing();
        (session.State, session.MarkedCooked, session.FrozenBatchId) = (CookSessionState.Finished, true, "b1");
        var model = CookSessionModel.Create(session, FlowPeople(), CookView.Finish, null, FlowNow, Zone) with { FrozenBatch = new FreezerBatch { Id = "b1", Name = "Spaghetti bolognese", Portions = 0 } };
        var root = await UiRenderer.RenderAsync<CookLive>(new Dictionary<string, object?> { ["Model"] = model });
        Assert.Contains("Frozen: for later on the plan", Text(root));
        Assert.DoesNotContain("Freeze now", Text(root));
        Assert.EndsWith("What's for later is in the freezer.", CookText.FinishedNotice(session, true));
    }
}
